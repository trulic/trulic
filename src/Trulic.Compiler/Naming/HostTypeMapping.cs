using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Naming;

/// <summary>The host C# type each Trulic built-in type emits as.</summary>
public static class HostTypeMapping
{
    public static string MapType(string trulicType) => MapTypeBuiltIn(trulicType);

    internal static string MapTypeBuiltIn(string trulicType) =>
        TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(trulicType) switch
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

    internal static readonly System.Collections.Generic.IReadOnlyCollection<string>
        NamesThisTierMapped = new[] { "Zone", "DayOfWeek", "CalendarDuration" };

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

    internal static bool HasStringLiteralScalar(string trulicType) =>
        StringLiteralScalars.ContainsKey(trulicType);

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

    public static string MapCapabilityType(string capability) => capability switch
    {
        "Moment" => EmittedFrameworkTypeNames.DateTimeOffset,
        "CauseId" => EmittedFrameworkTypeNames.Guid,
        "Collation" => EmittedTypeNames.Collation,
        _ => "object"
    };

    /// <summary>The C# spelling of <paramref name="typeRef"/> read from its written form, with no binding:
    /// a built-in container spells as its runtime type, a trait as its interface, and any other name as
    /// <paramref name="mapType"/> maps it.</summary>
    public static string SpellType(
        TypeRef typeRef, EmitContext? context = null, Func<string, string?>? qualifyUserHead = null,
        Func<TypeRef, string>? recurse = null, Func<string, string>? mapType = null)
    {
        recurse ??= t => SpellType(t, context, qualifyUserHead, recurse: null, mapType);
        mapType ??= MapTypeBuiltIn;

        if (typeRef.Name == "Option" && typeRef.TypeArgs.Count == 1)
            return $"{EmittedTypeNames.Option}<{recurse(typeRef.TypeArgs[0])}>";

        if (typeRef.Name == "Result" && typeRef.TypeArgs.Count == 2)
            return $"{EmittedTypeNames.Result}<{recurse(typeRef.TypeArgs[0])}, {recurse(typeRef.TypeArgs[1])}>";

        if (typeRef.Name == "List" && typeRef.TypeArgs.Count == 1)
            return $"{EmittedTypeNames.TrulicList}<{recurse(typeRef.TypeArgs[0])}>";

        if (typeRef.Name == "Map" && typeRef.TypeArgs.Count == 2)
            return $"{EmittedTypeNames.TrulicMap}<{recurse(typeRef.TypeArgs[0])}, {recurse(typeRef.TypeArgs[1])}>";

        var baseName = mapType(typeRef.Name);
        if (context is not null && context.TraitNames.Contains(typeRef.Name))
            baseName = EmittedTypeNames.ForTrait(typeRef.Name);
        if (qualifyUserHead?.Invoke(typeRef.Name) is { } qualified)
            baseName = qualified;

        if (typeRef.TypeArgs.Count > 0)
        {
            var args = string.Join(", ", typeRef.TypeArgs.Select(recurse));
            return $"{baseName}<{args}>";
        }

        return baseName;
    }

    /// <summary>The C# spelling of <paramref name="type"/> read from its written head and type arguments, as
    /// <see cref="SpellType(TypeRef, EmitContext?, Func{string, string?}?, Func{TypeRef, string}?, Func{string, string}?)"/>
    /// spells its written node.</summary>
    internal static string SpellType(
        Hir.BoundTypeRef type, EmitContext? context = null, Func<string, string?>? qualifyUserHead = null,
        Func<Hir.BoundTypeRef, string>? recurse = null, Func<string, string>? mapType = null)
    {
        recurse ??= argument => SpellType(argument, context, qualifyUserHead, recurse: null, mapType);
        mapType ??= MapTypeBuiltIn;

        var head = type.Head;
        var arguments = type.Arguments;
        switch (head, arguments.Length)
        {
            case ("Option", 1):
                return $"{EmittedTypeNames.Option}<{recurse(arguments[0])}>";
            case ("Result", 2):
                return $"{EmittedTypeNames.Result}<{recurse(arguments[0])}, {recurse(arguments[1])}>";
            case ("List", 1):
                return $"{EmittedTypeNames.TrulicList}<{recurse(arguments[0])}>";
            case ("Map", 2):
                return $"{EmittedTypeNames.TrulicMap}<{recurse(arguments[0])}, {recurse(arguments[1])}>";
        }

        var baseName = mapType(head);
        if (context is not null && context.TraitNames.Contains(head))
            baseName = EmittedTypeNames.ForTrait(head);
        if (qualifyUserHead?.Invoke(head) is { } qualified)
            baseName = qualified;

        return arguments.Length > 0 ? $"{baseName}<{string.Join(", ", arguments.Select(recurse))}>" : baseName;
    }
}
