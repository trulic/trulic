using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

public static class CommonEmitter
{
    [ThreadStatic]
    private static Analysis.ModuleAnalysis? _typeAnalysis;

    [ThreadStatic]
    private static IReadOnlyDictionary<string, string>? _typeNamespaces;

    [ThreadStatic]
    private static bool _qualifyCurrentModuleTypes;

    [ThreadStatic]
    private static IReadOnlyCollection<string>? _memberNames;

    [ThreadStatic]
    private static IReadOnlyDictionary<string, string>? _tagTypeNames;

    [ThreadStatic]
    private static (string Declaration, IReadOnlyDictionary<string, string> Names)? _emittedTypeParameters;

    internal static IDisposable EmittingTypeParameters(string declaration, IReadOnlyDictionary<string, string> names)
    {
        var previous = _emittedTypeParameters;
        _emittedTypeParameters = (declaration, names);
        return new TypeParameterScope(previous);
    }

    private sealed class TypeParameterScope((string, IReadOnlyDictionary<string, string>)? previous) : IDisposable
    {
        public void Dispose() => _emittedTypeParameters = previous;
    }

    private static string EmittedTypeParameter(Analysis.BoundTypeIdentity.TypeParameter parameter) =>
        _emittedTypeParameters is { } scope
        && string.Equals(scope.Declaration, parameter.DeclarationName, StringComparison.Ordinal)
            ? GenericParameterEmission.Emitted(scope.Names, parameter.Name)
            : parameter.Name;

    internal static void SetTagTypeNames(IReadOnlyDictionary<string, string>? names) =>
        _tagTypeNames = names;

    internal static readonly IReadOnlyCollection<string> ObjectMemberNames =
        ["Equals", "GetHashCode", "ToString", "GetType", "MemberwiseClone", "ReferenceEquals", "Finalize"];

    internal static bool MemberHides(string name) => _memberNames?.Contains(name) == true;

    internal static void SetTypeAnalysis(
        Analysis.ModuleAnalysis? analysis,
        IReadOnlyDictionary<string, string>? typeNamespaces = null,
        bool qualifyCurrentModuleTypes = false,
        IReadOnlyCollection<string>? memberNames = null)
    {
        _typeAnalysis = analysis;
        _typeNamespaces = typeNamespaces;
        _qualifyCurrentModuleTypes = qualifyCurrentModuleTypes;
        _memberNames = memberNames;
    }

    internal static Analysis.ModuleAnalysis? TypeAnalysis => _typeAnalysis;

    internal static void ClearEmissionContext()
    {
        _typeAnalysis = null;
        _typeNamespaces = null;
        _qualifyCurrentModuleTypes = false;
        _memberNames = null;
        _tagTypeNames = null;
        _namesOwnedInCSharp = null;
    }

    internal static bool EmissionContextCleared =>
        _typeAnalysis is null &&
        _typeNamespaces is null &&
        !_qualifyCurrentModuleTypes &&
        _memberNames is null &&
        _tagTypeNames is null &&
        _namesOwnedInCSharp is null;

    internal static IEnumerable<T> EnumerateWithOwnedContext<T>(IEnumerable<T> source)
    {
        try
        {
            foreach (var item in source)
                yield return item;
        }
        finally
        {
            ExpressionEmitter.ClearRegistries();
            ClearEmissionContext();
        }
    }

    public const string CoverageExclusionAttribute =
        "[" + EmittedFrameworkTypeNames.ExcludeFromCodeCoverageAttribute + "]";

    public static string EscapeStringLiteral(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        foreach (char c in value)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\0': sb.Append("\\0"); break;
                case '\u2028': sb.Append("\\u2028"); break;
                case '\u2029': sb.Append("\\u2029"); break;
                default:
                    if (char.IsControl(c))
                        sb.Append("\\u").Append(((int)c).ToString("X4"));
                    else
                        sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }

    public static string MapType(string trulicType)
    {
        if (OwnsANameThisTierMapped(trulicType))
            return trulicType;

        return TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(trulicType) switch
        {
            "TrulicBytes" => EmittedTypeNames.TrulicBytes,
            "CalendarShiftFault" => EmittedTypeNames.CalendarShiftFault,
            "DaylightSavingFault" => EmittedTypeNames.DaylightSavingFault,
            "Locale" => EmittedTypeNames.Locale,
            "Trulic.Runtime.CalendarDuration" => EmittedTypeNames.CalendarDuration,
            "Trulic.Runtime.Collation" => EmittedTypeNames.Collation,
            "Trulic.Runtime.DayOfWeek" => EmittedTypeNames.DayOfWeek,
            "Trulic.Runtime.Zone" => EmittedTypeNames.Zone,
            "Trulic.Runtime.Rational" => EmittedTypeNames.Rational,
            "Guid" or "System.Guid" => EmittedFrameworkTypeNames.Guid,
            "DateTimeOffset" or "System.DateTimeOffset" => EmittedFrameworkTypeNames.DateTimeOffset,
            "System.DateTime" => EmittedFrameworkTypeNames.DateTime,
            "DateOnly" or "System.DateOnly" => EmittedFrameworkTypeNames.DateOnly,
            "TimeOnly" or "System.TimeOnly" => EmittedFrameworkTypeNames.TimeOnly,
            "TimeSpan" or "System.TimeSpan" => EmittedFrameworkTypeNames.TimeSpan,
            var mapped => mapped,
        };
    }

    [System.ThreadStatic]
    private static System.Collections.Generic.IReadOnlyCollection<string>? _namesOwnedInCSharp;

    public static void SetBuiltInNamesOwnedInCSharp(
        System.Collections.Generic.IReadOnlyCollection<string>? names) => _namesOwnedInCSharp = names;

    internal static readonly System.Collections.Generic.IReadOnlyCollection<string>
        NamesThisTierMapped = new[] { "Zone", "DayOfWeek", "CalendarDuration" };

    private static bool OwnsANameThisTierMapped(string name) =>
        _namesOwnedInCSharp is { } owned
        && owned.Contains(name)
        && NamesThisTierMapped.Contains(name);

    public static string MapVariantOwner(
        string ownerName, System.Collections.Generic.IReadOnlyCollection<string>? ownedInCSharp) =>
        Analysis.VariantDomains.IsBuiltInUnionName(ownerName)
        && ownedInCSharp?.Contains(ownerName) != true
            ? MapType(ownerName)
            : ownerName;

    private static readonly System.Collections.Generic.Dictionary<string, string> StringLiteralScalars =
        new(System.StringComparer.Ordinal)
        {
            ["Uuid"] = $"new {EmittedFrameworkTypeNames.Guid}({{0}})",
            ["Instant"] = EmittedFrameworkTypeNames.DateTimeOffset + ".Parse({0}, " + InvariantCulture + ", {1})",
            ["LocalDateTime"] = EmittedFrameworkTypeNames.DateTime + ".Parse({0}, " + InvariantCulture
                + ", " + EmittedFrameworkTypeNames.DateTimeStyles + ".None)",
            ["Date"] = EmittedFrameworkTypeNames.DateOnly + ".Parse({0}, " + InvariantCulture + ")",
            ["Time"] = EmittedFrameworkTypeNames.TimeOnly + ".Parse({0}, " + InvariantCulture + ")",
            ["Duration"] = EmittedTypeNames.TrulicDuration + ".Parse({0})",
            ["Collation"] = EmittedTypeNames.Collation + ".For({0})",
        };

    private const string InvariantCulture = EmittedFrameworkTypeNames.InvariantCulture;

    public static System.Collections.Generic.IEnumerable<string> StringLiteralScalarNames =>
        StringLiteralScalars.Keys.Where(name => !Analysis.Capabilities.IsCapabilityOnlyType(name));

    public static string? StringLiteralHostType(string? trulicType) =>
        trulicType is not null && StringLiteralScalars.ContainsKey(trulicType)
            ? MapType(trulicType)
            : null;

    public static string? EmitStringLiteralScalar(string? trulicType, string csLiteral) =>
        trulicType is not null && StringLiteralScalars.TryGetValue(trulicType, out var shape)
            ? string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                shape, csLiteral, InstantStyles)
            : null;

    private static readonly string InstantStyles =
        Analysis.HostInstantFormats.RenderCSharpStyles(EmittedFrameworkTypeNames.DateTimeStyles);

    public static bool IsHostScalarType(string csType) =>
        HostScalarTypes.Contains(csType)
        && !Analysis.Capabilities.Declared.Any(capability =>
            Analysis.Capabilities.DeclaredType(capability) is { } type
            && Analysis.Capabilities.IsCapabilityOnlyType(type.Name)
            && string.Equals(MapType(type.Name), csType, System.StringComparison.Ordinal));

    public static System.Collections.Generic.IReadOnlyList<string> HostMappedScalarNames =>
        HostMapped.Where(name => !Analysis.Capabilities.IsCapabilityOnlyType(name)).ToArray();

    private static readonly System.Collections.Generic.List<string> HostMapped = new();

    private static readonly System.Collections.Generic.HashSet<string> HostScalarTypes =
        BuildHostScalarTypes();

    private static System.Collections.Generic.HashSet<string> BuildHostScalarTypes()
    {
        var set = new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);
        foreach (var name in Analysis.SymbolTable.AllBuiltInTypeNames(includeErrorTypes: true))
        {
            var policyMapped = TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(name);
            if (string.Equals(policyMapped, name, System.StringComparison.Ordinal))
                continue;
            set.Add(MapType(name));
            HostMapped.Add(name);
        }
        HostMapped.Sort(System.StringComparer.Ordinal);
        return set;
    }

    public static string ResolveType(TypeRef typeRef, EmitContext? context = null) =>
        ResolveType(typeRef, context, qualifyUserHead: null);

    public static string ResolveType(
        TypeRef typeRef, EmitContext? context, Func<string, string?>? qualifyUserHead)
    {
        string Recurse(TypeRef t) => ResolveType(t, context, qualifyUserHead);

        if (_typeAnalysis?.BindType(typeRef) is { } bound)
        {
            return RenderBoundType(bound, moduleName =>
                _typeNamespaces is not null
                && _typeNamespaces.TryGetValue(moduleName, out var resolved)
                    ? resolved
                    : null,
                _qualifyCurrentModuleTypes,
                qualifyUserHead);
        }

        if (typeRef.Name == "Option" && typeRef.TypeArgs.Count == 1)
            return $"{EmittedTypeNames.Option}<{Recurse(typeRef.TypeArgs[0])}>";

        if (typeRef.Name == "Result" && typeRef.TypeArgs.Count == 2)
            return $"{EmittedTypeNames.Result}<{Recurse(typeRef.TypeArgs[0])}, {Recurse(typeRef.TypeArgs[1])}>";

        if (typeRef.Name == "List" && typeRef.TypeArgs.Count == 1)
            return $"{EmittedTypeNames.TrulicList}<{Recurse(typeRef.TypeArgs[0])}>";

        if (typeRef.Name == "Map" && typeRef.TypeArgs.Count == 2)
            return $"{EmittedTypeNames.TrulicMap}<{Recurse(typeRef.TypeArgs[0])}, {Recurse(typeRef.TypeArgs[1])}>";

        var baseName = MapType(typeRef.Name);
        if (context is not null && context.TraitNames.Contains(typeRef.Name))
            baseName = EmittedTypeNames.ForTrait(typeRef.Name);
        if (qualifyUserHead?.Invoke(typeRef.Name) is { } qualified)
            baseName = qualified;

        if (typeRef.TypeArgs.Count > 0)
        {
            var args = string.Join(", ", typeRef.TypeArgs.Select(Recurse));
            return $"{baseName}<{args}>";
        }

        return baseName;
    }

    internal static string ResolveTypeName(string name) => ResolveType(TypeRef.Simple(name));

    internal static string ResolveType(Analysis.BoundType bound) =>
        RenderBoundType(bound, moduleName =>
            _typeNamespaces is not null
            && _typeNamespaces.TryGetValue(moduleName, out var resolved)
                ? resolved
                : null,
            _qualifyCurrentModuleTypes,
            qualifyUserHead: null);

    internal static TypeRef? ResolveMemberType(TypeRef ownerType, string memberName)
    {
        var owner = _typeAnalysis?.BindType(ownerType);
        return owner is null ? null : _typeAnalysis!.MemberTypeOf(owner, memberName)?.Type;
    }

    internal static void AddAliasReachableDeclaredTypeNames(
        IDictionary<string, string> names, TypeRef aliasType)
    {
        if (_typeAnalysis?.BindType(aliasType) is not { } bound)
            return;

        void Add(Analysis.BoundType type)
        {
            if (type.Identity is Analysis.BoundTypeIdentity.Declared declared
                && !names.ContainsKey(declared.Name))
            {
                names[declared.Name] = ResolveDeclaredTypeName(declared.ModuleName, declared.Name);
            }
            foreach (var argument in type.TypeArguments)
                Add(argument);
        }

        Add(bound);
        if (_typeAnalysis.ResolveBaseType(bound) is { } resolved)
        {
            foreach (var hop in resolved.AliasPath)
                Add(hop);
            Add(resolved.Base);
        }
    }

    internal static string ResolveDeclaredTypeName(string moduleName, string name)
    {
        if (string.Equals(moduleName, Analysis.VariantDomains.BuiltInModule, StringComparison.Ordinal))
            return MapType(name);
        var emittedName = name;
        if (_typeNamespaces is not null && _typeNamespaces.TryGetValue(moduleName, out var resolved))
            return $"global::{resolved}.{emittedName}";
        return $"global::{moduleName}.{emittedName}";
    }

    internal static string ResolveEmissionTypeName(string moduleName, string name) =>
        !_qualifyCurrentModuleTypes
        && string.Equals(moduleName, _typeAnalysis?.Module.Name, StringComparison.Ordinal)
            ? ResolveTypeName(name)
            : ResolveDeclaredTypeName(moduleName, name);

    internal static string SpellBoundType(
        Analysis.BoundType type,
        Func<string, string?> declaringNamespace)
        => RenderBoundType(type, declaringNamespace, qualifyCurrentModule: true, qualifyUserHead: null);

    internal static string SpellBoundType(
        Analysis.BoundType type,
        Func<string, string?> declaringNamespace,
        Func<string, string?>? substituteTypeParameter)
        => RenderBoundType(type, declaringNamespace, qualifyCurrentModule: true, substituteTypeParameter);

    private static string RenderBoundType(
        Analysis.BoundType type,
        Func<string, string?> declaringNamespace,
        bool qualifyCurrentModule,
        Func<string, string?>? qualifyUserHead)
    {
        string Recurse(Analysis.BoundType argument) =>
            RenderBoundType(argument, declaringNamespace, qualifyCurrentModule, qualifyUserHead);

        var arguments = type.TypeArguments.Count == 0
            ? string.Empty
            : $"<{string.Join(", ", type.TypeArguments.Select(Recurse))}>";
        return type.Identity switch
        {
            Analysis.BoundTypeIdentity.BuiltIn { Name: "Option" }
                when type.TypeArguments.Count == 1 => $"{EmittedTypeNames.Option}<{Recurse(type.TypeArguments[0])}>",
            Analysis.BoundTypeIdentity.BuiltIn { Name: "Result" }
                when type.TypeArguments.Count == 2 =>
                $"{EmittedTypeNames.Result}<{Recurse(type.TypeArguments[0])}, {Recurse(type.TypeArguments[1])}>",
            Analysis.BoundTypeIdentity.BuiltIn { Name: "List" }
                when type.TypeArguments.Count == 1 => $"{EmittedTypeNames.TrulicList}<{Recurse(type.TypeArguments[0])}>",
            Analysis.BoundTypeIdentity.BuiltIn { Name: "Map" }
                when type.TypeArguments.Count == 2 =>
                $"{EmittedTypeNames.TrulicMap}<{Recurse(type.TypeArguments[0])}, {Recurse(type.TypeArguments[1])}>",
            // A map's entry lowers to the host pair (MapEntry).
            Analysis.BoundTypeIdentity.BuiltIn { Name: Analysis.MapEntry.TypeName }
                when type.TypeArguments.Count == 2 =>
                $"{EmittedFrameworkTypeNames.KeyValuePair}<{Recurse(type.TypeArguments[0])}, {Recurse(type.TypeArguments[1])}>",
            Analysis.BoundTypeIdentity.BuiltIn builtIn =>
                MapType(builtIn.Name) + arguments,
            Analysis.BoundTypeIdentity.Declared declared =>
                RenderDeclaredType(type, declared, arguments, declaringNamespace, qualifyCurrentModule, qualifyUserHead),
            Analysis.BoundTypeIdentity.TypeParameter parameter =>
                (qualifyUserHead?.Invoke(parameter.Name) ?? EmittedTypeParameter(parameter)) + arguments,
            Analysis.BoundTypeIdentity.Case @case =>
                RenderBoundType(
                    type with
                    {
                        Type = new TypeRef(@case.UnionName, type.Type.TypeArgs, type.Type.Location),
                        Identity = new Analysis.BoundTypeIdentity.Declared(@case.ModuleName, @case.UnionName),
                    },
                    declaringNamespace, qualifyCurrentModule, qualifyUserHead) + ".Variants." + @case.CaseName,
            _ => throw new InvalidOperationException("Unknown bound type identity."),
        };
    }

    private static string RenderDeclaredType(
        Analysis.BoundType type,
        Analysis.BoundTypeIdentity.Declared declared,
        string arguments,
        Func<string, string?> declaringNamespace,
        bool qualifyCurrentModule,
        Func<string, string?>? qualifyUserHead)
    {
        var emittedName = _typeAnalysis?.DeclarationOf(type)?.Declaration is TraitDecl
                ? EmittedTypeNames.ForTrait(declared.Name)
                : declared.Name;
        var isCurrentModule = string.Equals(
            declared.ModuleName, _typeAnalysis?.Module.Name, StringComparison.Ordinal);
        if (!qualifyCurrentModule && isCurrentModule && _memberNames?.Contains(emittedName) != true)
            return (qualifyUserHead?.Invoke(declared.Name) ?? emittedName) + arguments;

        var targetNamespace = declaringNamespace(declared.ModuleName) ?? declared.ModuleName;
        return $"global::{targetNamespace}.{emittedName}{arguments}";
    }

    public static string MapCapabilityType(string capability) => capability switch
    {
        "Moment" => EmittedFrameworkTypeNames.DateTimeOffset,
        "CauseId" => EmittedFrameworkTypeNames.Guid,
        "Collation" => EmittedTypeNames.Collation,
        _ => "object"
    };

    public static string CapabilityParameter(string capability) =>
        $"{MapCapabilityType(capability)} {EscapeCSharpIdentifier(ToCamelCase(capability))}";

    public static string CapabilityReference(string capability) =>
        EscapeCSharpIdentifier(ToCamelCase(capability));

    public static string CapabilityDoc(string capability) => capability switch
    {
        "Moment" => "<c>Moment</c> capability: the frozen UTC instant for this operation. A required host-supplied value — the domain never reads the clock itself (ADR-0011).",
        "CauseId" => "<c>CauseId</c> capability: the correlation id linking any emitted events back to their cause. A required host-supplied value — the domain never generates identity itself (ADR-0011).",
        _ => $"<c>{capability}</c> capability: a required host-supplied value (ADR-0011).",
    };

    internal const string RuntimeEquality = EmittedTypeNames.TrulicEquality;

    internal const string RuntimeRender = EmittedTypeNames.TrulicRender;

    internal const string RuntimeOrdering = EmittedTypeNames.TrulicOrdering;

    internal static string OrderingCall(string? type, string left, string right) =>
        type is null
            ? $"{RuntimeOrdering}.Compare({left}, {right})"
            : $"{RuntimeOrdering}.Compare<{type}>({left}, {right})";

    internal static string OrderingComparer(string type) =>
        $"{RuntimeOrdering}.ComparerOf<{type}>()";

    internal static readonly IReadOnlyCollection<string> RecordMembers = new HashSet<string>(StringComparer.Ordinal)
    {
        "Equals", "GetHashCode", "ToString", "PrintMembers", "EqualityContract",
    };

    internal static readonly IReadOnlyCollection<string> PositionalRecordMembers =
        new HashSet<string>(RecordMembers.Append("Deconstruct"), StringComparer.Ordinal);

    internal const string RecordForbiddenMember = "Clone";

    internal static readonly IReadOnlyCollection<string> ReservedObjectMembers = new HashSet<string>(StringComparer.Ordinal)
    {
        "GetType", "MemberwiseClone", "ReferenceEquals",
    };

    internal static readonly IReadOnlyCollection<string> HiddenObjectMembers = new HashSet<string>(StringComparer.Ordinal)
    {
        "Equals", "GetHashCode", "ToString", "GetType", "MemberwiseClone", "ReferenceEquals",
    };

    internal static readonly IReadOnlyCollection<string> ParameterlessObjectMethods = new HashSet<string>(
        HiddenObjectMembers.Where(name => ParameterlessObjectMethod(name) is not null),
        StringComparer.Ordinal);

    internal static string HidingWarning(string name, bool byMethod) =>
        byMethod && ParameterlessObjectMethod(name) is { IsVirtual: true } ? "CS0114" : "CS0108";

    private static System.Reflection.MethodInfo? ParameterlessObjectMethod(string name) =>
        typeof(object).GetMethod(
            name,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static
                | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
            binder: null,
            Type.EmptyTypes,
            modifiers: null);

    public static void EmitValueEquality(
        StringBuilder sb, string fullName, IReadOnlyList<(string Name, string Type)> members, bool derived,
        string indent = "    ")
    {
        if (sb is null) throw new ArgumentNullException(nameof(sb));
        if (members is null) throw new ArgumentNullException(nameof(members));

        var body = indent + "    ";
        sb.AppendLine($"{indent}public bool Equals({fullName}? other)");
        sb.AppendLine($"{indent}{{");
        sb.AppendLine($"{body}if (other is null) return false;");
        sb.AppendLine($"{body}if (object.ReferenceEquals(this, other)) return true;");
        var conditions = members.Select(m => $"{RuntimeEquality}.AreEqual<{m.Type}>(this.{m.Name}, other.{m.Name})").ToList();
        if (derived) conditions.Insert(0, "base.Equals(other)");
        sb.AppendLine(conditions.Count > 0
            ? $"{body}return {string.Join($"\n{body}    && ", conditions)};"
            : $"{body}return true;");
        sb.AppendLine($"{indent}}}");
        sb.AppendLine();

        sb.AppendLine($"{indent}public override int GetHashCode()");
        sb.AppendLine($"{indent}{{");
        sb.AppendLine(derived ? $"{body}int hash = base.GetHashCode();" : $"{body}int hash = 17;");
        foreach (var member in members)
            sb.AppendLine($"{body}hash = unchecked((hash * 31) + {RuntimeEquality}.HashOf<{member.Type}>(this.{member.Name}));");
        sb.AppendLine($"{body}return hash;");
        sb.AppendLine($"{indent}}}");
        sb.AppendLine();
    }

    public static void EmitValueRendering(
        StringBuilder sb, IReadOnlyList<string> members, bool derived, string indent = "    ")
    {
        if (sb is null) throw new ArgumentNullException(nameof(sb));
        if (members is null) throw new ArgumentNullException(nameof(members));
        if (members.Count == 0) return;

        var body = indent + "    ";
        var modifier = derived ? "protected override" : "private";
        sb.AppendLine($"{indent}{modifier} bool PrintMembers({EmittedFrameworkTypeNames.StringBuilder} builder)");
        sb.AppendLine($"{indent}{{");
        for (var i = 0; i < members.Count; i++)
        {
            var separator = i == 0 ? "" : ", ";
            sb.AppendLine(
                $"{body}builder.Append(\"{separator}{members[i]} = \")"
                + $".Append({RuntimeRender}.Describe(this.{members[i]}));");
        }
        sb.AppendLine($"{body}return true;");
        sb.AppendLine($"{indent}}}");
        sb.AppendLine();
    }

    internal static void EmitDeclaredVariantPayload(StringBuilder sb, IReadOnlyList<FieldDecl> fields, string indent)
    {
        var pair = $"{EmittedFrameworkTypeNames.KeyValuePair}<string, object?>";
        var payload = fields.Count == 0
            ? $"{EmittedFrameworkTypeNames.Array}.Empty<{pair}>()"
            : $"new {pair}[] {{ {string.Join(", ", fields.Select(f => $"new {pair}(\"{f.Name}\", this.{f.Name})"))} }}";
        sb.AppendLine($"{indent}{EmittedFrameworkTypeNames.IReadOnlyList}<{pair}> {EmittedTypeNames.IDeclaredVariant}.Payload => {payload};");
    }

    public static string? NormalizeInstantExpr(TypeRef type, string expr, int depth = 0)
    {
        if (type is null) throw new ArgumentNullException(nameof(type));

        if (type is { Name: "Instant", TypeArgs.Count: 0 })
            return $"{expr}.ToUniversalTime()";

        var element = type switch
        {
            { Name: "Option" or "List", TypeArgs.Count: 1 } => type.TypeArgs[0],
            { Name: "Map", TypeArgs.Count: 2 } => type.TypeArgs[1],
            _ => null,
        };
        if (element is null)
            return null;

        var item = "__u" + depth.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var inner = NormalizeInstantExpr(element, item, depth + 1);
        if (inner is null)
            return null;

        var e = ResolveType(element);
        if (type.Name == "Option")
            return $"{expr}.Map<{e}>(static ({e} {item}) => {inner})";
        if (type.Name == "List")
            return $"{EmittedTypeNames.TrulicList}.Of<{e}>("
                   + $"{expr}.Select<{e}, {e}>(static ({e} {item}) => {inner}).ToArray<{e}>())";
        var k = ResolveType(type.TypeArgs[0]);
        var entry = $"{EmittedFrameworkTypeNames.KeyValuePair}<{k}, {e}>";
        return $"{EmittedTypeNames.TrulicMap}.Of<{k}, {e}>("
               + $"{expr}.Select<{entry}, ({k}, {e})>(static ({entry} __e{depth}) => (__e{depth}.Key, "
               + $"{NormalizeInstantExpr(element, $"__e{depth}.Value", depth + 1)})).ToArray<({k}, {e})>())";
    }

    public static void EmitInstantNormalization(
        StringBuilder sb, IReadOnlyList<FieldDecl> fields, string indent = "    ", Func<string, bool>? hides = null,
        Func<FieldDecl, string>? attributes = null)
    {
        if (sb is null) throw new ArgumentNullException(nameof(sb));
        if (fields is null) throw new ArgumentNullException(nameof(fields));

        foreach (var field in fields)
        {
            if (NormalizeInstantExpr(field.Type, field.Name) is not { } fromParameter)
                continue;

            var backing = "__utc_" + field.Name;
            var csType = ResolveType(field.Type);
            var fromValue = NormalizeInstantExpr(field.Type, "value")!;
            sb.AppendLine($"{indent}private readonly {csType} {backing} = {fromParameter};");
            sb.AppendLine(
                $"{indent}{attributes?.Invoke(field)}public {(hides?.Invoke(field.Name) == true ? "new " : "")}{csType} {field.Name} {{ get => {backing}; "
                + $"init => {backing} = {fromValue}; }}");
            sb.AppendLine();
        }
    }

    public static string PositionalPropertyAttributes(FieldDecl field, Func<FieldDecl, string> attributes)
    {
        if (field is null) throw new ArgumentNullException(nameof(field));
        if (attributes is null) throw new ArgumentNullException(nameof(attributes));
        return NormalizeInstantExpr(field.Type, field.Name) is null ? attributes(field) : "";
    }

    public static string EmitInstantParameterNormalization(
        IReadOnlyList<ParamDecl> parameters, string indent)
    {
        if (parameters is null) throw new ArgumentNullException(nameof(parameters));

        var sb = new StringBuilder();
        foreach (var parameter in parameters)
        {
            var name = EscapeCSharpIdentifier(parameter.Name);
            if (NormalizeInstantExpr(parameter.Type, name) is { } normalized)
                sb.AppendLine($"{indent}{name} = {normalized};");
        }
        return sb.ToString();
    }

    public static string EmitCapabilityInstantNormalization(
        IReadOnlyList<string> capabilities, string indent)
    {
        if (capabilities is null) throw new ArgumentNullException(nameof(capabilities));

        var sb = new StringBuilder();
        foreach (var capability in capabilities)
        {
            if (!string.Equals(MapCapabilityType(capability), EmittedFrameworkTypeNames.DateTimeOffset, StringComparison.Ordinal))
                continue;
            var name = CapabilityReference(capability);
            sb.AppendLine($"{indent}{name} = {name}.ToUniversalTime();");
        }
        return sb.ToString();
    }

    public static string EmitUsings() =>
        """
        using System.Linq;
        using Trulic.Runtime;
        """;

    public static string WrapInNamespace(string ns, string body)
    {
        return $"""
        // <auto-generated/>
        #nullable enable
        {EmitUsings()}

        namespace {ns};

        {body}
        """;
    }

    public static string EmitDocComment(
        DocComment? doc, string indent = "", IReadOnlyDictionary<string, string>? crefs = null)
    {
        if (doc is null) return "";
        var sb = new StringBuilder();
        sb.AppendLine($"{indent}/// <summary>");
        foreach (var line in XmlDocMarkdown.Render(doc.Text, crefs))
            sb.AppendLine($"{indent}/// {line}");
        sb.AppendLine($"{indent}/// </summary>");
        return sb.ToString();
    }

    public static string EmitFunctionXmlDoc(
        DocComment? doc,
        string indent = "",
        IReadOnlyList<string>? capabilities = null,
        IReadOnlyDictionary<string, string>? crefs = null)
    {
        var sb = new StringBuilder(EmitDocComment(doc, indent, crefs));

        if (capabilities is { Count: > 0 })
        {
            foreach (var cap in capabilities)
                sb.AppendLine(
                    $"{indent}/// <param name=\"{ToCamelCase(cap)}\">{CapabilityDoc(cap)}</param>");
        }

        return sb.ToString();
    }

    public static string EmitRationaleXmlDoc(
        RationaleBlock? rationale, IReadOnlyDictionary<string, string>? crefs = null)
    {
        if (rationale is null || string.IsNullOrWhiteSpace(rationale.Text)) return "";
        var sb = new StringBuilder();
        sb.AppendLine("/// <remarks>");
        sb.AppendLine("/// <para><strong>Rationale:</strong></para>");
        foreach (var line in XmlDocMarkdown.Render(rationale.Text, crefs, paragraphs: true))
            sb.AppendLine($"/// {line}");
        sb.AppendLine("/// </remarks>");
        return sb.ToString();
    }

    internal static string EscapeXmlText(string text) =>
        System.Security.SecurityElement.Escape(text)
            .Replace("\u2028", "&#x2028;")
            .Replace("\u2029", "&#x2029;")
            .Replace("\u0085", "&#x85;");

    public static string ResolveVariantName(AstNode? target) => target switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr qid when qid.Parts.Count > 0 => qid.Parts[qid.Parts.Count - 1],
        CallExpr call => ResolveVariantName(call.Target),
        ConstructExpr construct => Analysis.TransitionGraph.TargetName(construct) ?? "Unknown",
        _ => "Unknown",
    };

    public static string MapOperator(string op) => op switch
    {
        "and" or "&&" => "&&",
        "or" or "||" => "||",
        "not" or "!" => "!",
        "==" => "==",
        "!=" => "!=",
        ">=" => ">=",
        "<=" => "<=",
        ">" => ">",
        "<" => "<",
        "+" => "+",
        "-" => "-",
        "*" => "*",
        "/" => "/",
        "%" => "%",
        _ => op
    };

    private static readonly HashSet<string> CSharpKeywords = new()
    {
        // Reserved keywords
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char",
        "checked", "class", "const", "continue", "decimal", "default", "delegate",
        "do", "double", "else", "enum", "event", "explicit", "extern", "false",
        "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit",
        "in", "int", "interface", "internal", "is", "lock", "long", "namespace",
        "new", "null", "object", "operator", "out", "override", "params", "private",
        "protected", "public", "readonly", "ref", "return", "sbyte", "sealed",
        "short", "sizeof", "stackalloc", "static", "string", "struct", "switch",
        "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked",
        "unsafe", "ushort", "using", "virtual", "void", "volatile", "while",
        // Contextual keywords significant in lambda/expression contexts
        "async", "await", "dynamic", "nameof", "var", "yield",
    };

    public static string EscapeCSharpIdentifier(string name) =>
        CSharpKeywords.Contains(name) ? $"@{name}" : name;

    public static string VariantBackingType(string qualifiedVariant)
    {
        var lastDot = qualifiedVariant.LastIndexOf('.');
        return lastDot < 0
            ? $"Variants.{qualifiedVariant}"
            : $"{qualifiedVariant[..lastDot]}.Variants.{qualifiedVariant[(lastDot + 1)..]}";
    }

    public static string ToCamelCase(string name) =>
        string.IsNullOrEmpty(name) ? name : char.ToLowerInvariant(name[0]) + name[1..];

    public static string ToPascalCase(string name) =>
        string.IsNullOrEmpty(name) ? name : char.ToUpperInvariant(name[0]) + name[1..];

    public static string EmitFieldTagAttributes(
        IReadOnlyList<TagApplication> tags,
        IReadOnlyDictionary<string, TagDecl>? tagDecls = null) =>
        EmitTagAttributes(tags, tagDecls, "property");

    public static string EmitParameterTagAttributes(
        IReadOnlyList<TagApplication> tags,
        IReadOnlyDictionary<string, TagDecl>? tagDecls = null) =>
        EmitTagAttributes(tags, tagDecls, "param");

    private static string EmitTagAttributes(
        IReadOnlyList<TagApplication> tags,
        IReadOnlyDictionary<string, TagDecl>? tagDecls,
        string target)
    {
        if (tags.Count == 0) return "";
        var parts = new List<string>();
        foreach (var t in tags)
        {
            var trulicArgs = new List<string> { $"\"{t.Name}\"" };
            if (tagDecls != null && tagDecls.TryGetValue(t.Name, out var decl))
            {
                if (decl.Propagates)
                    trulicArgs.Add("Propagates = true");
                if (decl.Blocks.Count > 0)
                {
                    var blocksLiteral = string.Join(", ", decl.Blocks.Select(b => $"\"{b}\""));
                    trulicArgs.Add($"Blocks = new[] {{ {blocksLiteral} }}");
                }
            }
            parts.Add($"[{target}: {EmittedTypeNames.TrulicTagAttribute}({string.Join(", ", trulicArgs)})]");

            var attrName = _tagTypeNames is not null
                && _tagTypeNames.TryGetValue(t.Name, out var resolvedTag)
                    ? resolvedTag
                    : EscapeCSharpIdentifier(t.Name);
            if (t.Args.Count == 0)
                parts.Add($"[{target}: {attrName}]");
            else
            {
                IEnumerable<FieldAssignment> ordered =
                    tagDecls != null && tagDecls.TryGetValue(t.Name, out var tagDecl)
                        ? tagDecl.Fields
                            .Select(f => t.Args.FirstOrDefault(a =>
                                a.Path.Count == 1 && a.Path[0] == f.Name))
                            .Where(a => a is not null)
                            .Cast<FieldAssignment>()
                        : t.Args;
                var args = string.Join(", ",
                    ordered.Select(a => ExpressionEmitter.Emit(a.Value)));
                parts.Add($"[{target}: {attrName}({args})]");
            }
        }
        return string.Join(" ", parts) + " ";
    }
}
