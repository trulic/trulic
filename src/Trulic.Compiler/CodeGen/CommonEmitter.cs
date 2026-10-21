using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Shared helpers for C# code generation: type mapping, using directives, etc.
/// </summary>
public static class CommonEmitter
{
    [ThreadStatic]
    private static Analysis.ModuleAnalysis? _typeAnalysis;

    [ThreadStatic]
    private static IReadOnlyDictionary<string, string>? _typeNamespaces;

    [ThreadStatic]
    private static bool _qualifyCurrentModuleTypes;

    [ThreadStatic]
    private static IReadOnlyDictionary<string, string>? _tagTypeNames;

    internal static void SetTagTypeNames(IReadOnlyDictionary<string, string>? names) =>
        _tagTypeNames = names;

    /// <summary>Sets the binding owner for type references emitted in the current module.</summary>
    internal static void SetTypeAnalysis(
        Analysis.ModuleAnalysis? analysis,
        IReadOnlyDictionary<string, string>? typeNamespaces = null,
        bool qualifyCurrentModuleTypes = false)
    {
        _typeAnalysis = analysis;
        _typeNamespaces = typeNamespaces;
        _qualifyCurrentModuleTypes = qualifyCurrentModuleTypes;
    }

    internal static void ClearEmissionContext()
    {
        _typeAnalysis = null;
        _typeNamespaces = null;
        _qualifyCurrentModuleTypes = false;
        _tagTypeNames = null;
        _namesOwnedInCSharp = null;
    }

    internal static bool EmissionContextCleared =>
        _typeAnalysis is null &&
        _typeNamespaces is null &&
        !_qualifyCurrentModuleTypes &&
        _tagTypeNames is null &&
        _namesOwnedInCSharp is null;

    /// <summary>
    /// Enumerates one top-level emitter and releases its shared module-scoped
    /// registries when enumeration completes or is disposed.
    /// </summary>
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

    /// <summary>
    /// Attribute stamped on every emitted type so IL-level coverage tools
    /// (dotnet-coverage, coverlet, VS) leave generated code out of an
    /// adopter's line/branch denominators. Coverage of the *logic* is
    /// measured at the Trulic source level by <c>trulic compile --report cobertura=…</c>
    /// (verification obligations + the Cobertura report), not by counting
    /// generated C# lines the host never calls (boundary parsers, manifests).
    /// </summary>
    public const string CoverageExclusionAttribute =
        "[" + EmittedFrameworkTypeNames.ExcludeFromCodeCoverageAttribute + "]";

    /// <summary>
    /// Escapes a string for safe embedding in a C# string literal. Beyond the
    /// obvious <c>\ " \n \r \t</c>, every remaining control character is emitted
    /// as a <c>\uXXXX</c> escape (and NUL as <c>\0</c>) so a Trulic string
    /// carrying <c>\0</c> or a <c>\xNN</c> control character (#421) lowers to
    /// valid, compiling C# rather than a raw control byte in the source.
    /// </summary>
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
                // C# counts U+2028 LINE SEPARATOR and U+2029 PARAGRAPH
                // SEPARATOR as new-line characters, which terminate a string
                // literal — a raw occurrence emits a physical newline inside
                // the literal (#465). U+0085 NEL is a control character and is
                // caught by the IsControl arm below.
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

    /// <summary>
    /// Maps a Trulic type name to its C# equivalent. The scalar ABI table is
    /// dogfooded policy (<c>TypeMappingPolicy.CsType</c>, compiled in through
    /// the bootstrap snapshot, ADR-0018); integer widths are guarded
    /// (checked arithmetic) at the emit sites in ExpressionEmitter.
    /// </summary>
    public static string MapType(string trulicType)
    {
        if (OwnsANameThisTierMapped(trulicType))
            return trulicType;
        if (string.Equals(trulicType, "Byte", StringComparison.Ordinal))
            return "byte";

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
            "Guid" or "System.Guid" => EmittedFrameworkTypeNames.Guid,
            "DateTimeOffset" or "System.DateTimeOffset" => EmittedFrameworkTypeNames.DateTimeOffset,
            "DateTime" or "System.DateTime" => EmittedFrameworkTypeNames.DateTime,
            "DateOnly" or "System.DateOnly" => EmittedFrameworkTypeNames.DateOnly,
            "TimeOnly" or "System.TimeOnly" => EmittedFrameworkTypeNames.TimeOnly,
            "TimeSpan" or "System.TimeSpan" => EmittedFrameworkTypeNames.TimeSpan,
            var mapped => mapped,
        };
    }

    /// <summary>
    /// The BUILT-IN names the module being emitted OWNS and lands in C# under.
    /// Owned means declared by the module or by one of its direct imports.
    /// Registered beside the other emit-time maps.
    /// </summary>
    [System.ThreadStatic]
    private static System.Collections.Generic.IReadOnlyCollection<string>? _namesOwnedInCSharp;

    /// <summary>Registers the set above. Null clears it.</summary>
    public static void SetBuiltInNamesOwnedInCSharp(
        System.Collections.Generic.IReadOnlyCollection<string>? names) => _namesOwnedInCSharp = names;

    /// <summary>
    /// The built-in names the ADR-0029 tiers gave a scalar-ABI row:
    /// <c>Zone</c> and <c>DayOfWeek</c> (#795), and <c>CalendarDuration</c>
    /// (#798). None of the three had one before.
    /// <para>
    /// TRULIC2003 rejects a type declaration of any mapped name. The retained
    /// declaration still owns downstream analysis and emission: exhaustiveness
    /// reads its union and a shape's members remain its own. Mapping the type
    /// position to the runtime type would make those stages disagree.
    /// </para>
    /// <para>
    /// Scoped to the three names this tier added. Reserved-name diagnostics
    /// retain rejected declarations for downstream analysis, so emission must
    /// keep the same owner while it reports them.
    /// <c>ZoneSurfaceRefusalTests.ADeclaredZone_OwnsItsOwnMembers</c> and
    /// <c>.ADeclaredDayOfWeek_EmitsAgainstTheDeclaredUnion</c> pin both halves.
    /// <c>.ADeclarationTakingAnotherCSharpName_LeavesTheNameOnTheRuntimeType</c>
    /// pins the declarations that take a different C# name.
    /// </para>
    /// </summary>
    internal static readonly System.Collections.Generic.IReadOnlyCollection<string>
        NamesThisTierMapped = new[] { "Zone", "DayOfWeek", "CalendarDuration" };

    /// <summary>Whether a type of one of those names takes the C# name too.
    /// The module or one of its direct imports declares it. The scalar ABI does
    /// not apply to such a name.</summary>
    private static bool OwnsANameThisTierMapped(string name) =>
        _namesOwnedInCSharp is { } owned
        && owned.Contains(name)
        && NamesThisTierMapped.Contains(name);

    /// <summary>
    /// The C# name of a segment that owns a VARIANT — the head of
    /// <c>Union.Variants.Variant</c>.
    /// <para>
    /// A variant owner is a union, not a scalar, so the scalar ABI does not
    /// apply to it. One family is the exception: a BUILT-IN union has a C# name
    /// the ABI states, and <c>DayOfWeek</c> needs its namespace because
    /// <c>System</c> carries a type of that name. So exactly those names map,
    /// and every other owner is emitted as written.
    /// </para>
    /// <para>
    /// <paramref name="ownedInCSharp"/> makes this a DECLARATION question rather
    /// than a name question. A <c>union DayOfWeek</c> rejected by TRULIC2003,
    /// or one imported from another invalid module, remains the downstream
    /// owner. Mapping its name to the runtime type would make the analyzer and
    /// emitter disagree.
    /// </para>
    /// </summary>
    public static string MapVariantOwner(
        string ownerName, System.Collections.Generic.IReadOnlyCollection<string>? ownedInCSharp) =>
        Analysis.VariantDomains.IsBuiltInUnionName(ownerName)
        && ownedInCSharp?.Contains(ownerName) != true
            ? MapType(ownerName)
            : ownerName;

    /// <summary>
    /// The scalars a STRING literal spells, with the C# expression that builds
    /// one. <c>{0}</c> is the emitted C# literal.
    /// <para>
    /// One table, two consumers. <c>ExpressionEmitter</c> builds the value.
    /// <c>ManifestEmitter</c> casts both sides of a verify comparison through
    /// <see cref="StringLiteralHostType"/>. One row list, so a scalar cannot
    /// gain a literal spelling in one and not the other. The HOST TYPE is
    /// never spelled here. It is read from <see cref="MapType"/>, the scalar
    /// ABI.
    /// </para>
    /// </summary>
    private static readonly System.Collections.Generic.Dictionary<string, string> StringLiteralScalars =
        new(System.StringComparer.Ordinal)
        {
            ["Uuid"] = $"new {EmittedFrameworkTypeNames.Guid}({{0}})",
            // The literal has already been refused unless it carries its own
            // offset (TRULIC2105), so `AssumeUniversal` never applies and no
            // zone comes from the machine. `AdjustToUniversal` puts the value at
            // offset zero, which is where every generated ingress puts one — so
            // a `+02:00` literal and its `Z` spelling are the same stored value,
            // not merely the same instant.
            //
            // This is non-exact `Parse`, so it accepts MORE text than
            // `HostInstantFormats.Classify` does. That asymmetry is safe only
            // because analysis is the gate: no literal reaches here without
            // matching the zoned set. It must not be read as the accepted-format
            // rule.
            ["Instant"] = EmittedFrameworkTypeNames.DateTimeOffset + ".Parse({0}, " + InvariantCulture + ", {1})",
            // A `DateTime` names a `Date` and a `Time` and no zone, so it
            // parses under `DateTimeStyles.None`. No style flag reads the
            // machine, and the value keeps `DateTimeKind.Unspecified`.
            // TRULIC2109 refuses a literal that carries a zone.
            ["DateTime"] = EmittedFrameworkTypeNames.DateTime + ".Parse({0}, " + InvariantCulture
                + ", " + EmittedFrameworkTypeNames.DateTimeStyles + ".None)",
            ["Date"] = EmittedFrameworkTypeNames.DateOnly + ".Parse({0}, " + InvariantCulture + ")",
            ["Time"] = EmittedFrameworkTypeNames.TimeOnly + ".Parse({0}, " + InvariantCulture + ")",
            // The one row whose parse is EXACTLY the accepted set. The literal
            // rule and the boundary parser both call this method. No text
            // reaches a TimeSpan through a looser reading.
            ["Duration"] = EmittedTypeNames.TrulicDuration + ".Parse({0})",
            ["Collation"] = EmittedTypeNames.Collation + ".For({0})",
        };

    private const string InvariantCulture = EmittedFrameworkTypeNames.InvariantCulture;

    /// <summary>
    /// The scalars a string literal spells. Published so a gate can DERIVE the
    /// set from the owner rather than scrape it out of a consumer's source.
    /// </summary>
    public static System.Collections.Generic.IEnumerable<string> StringLiteralScalarNames =>
        StringLiteralScalars.Keys.Where(name => !Analysis.Capabilities.IsCapabilityOnlyType(name));

    /// <summary>
    /// The C# type a string literal in a <paramref name="trulicType"/> position
    /// lowers to, or null when no string literal spells that type.
    /// </summary>
    public static string? StringLiteralHostType(string? trulicType) =>
        trulicType is not null && StringLiteralScalars.ContainsKey(trulicType)
            ? MapType(trulicType)
            : null;

    /// <summary>
    /// The C# expression that builds a <paramref name="trulicType"/> value from
    /// the emitted string literal <paramref name="csLiteral"/>. Null when no
    /// string literal spells that type.
    /// </summary>
    public static string? EmitStringLiteralScalar(string? trulicType, string csLiteral) =>
        trulicType is not null && StringLiteralScalars.TryGetValue(trulicType, out var shape)
            ? string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                shape, csLiteral, InstantStyles)
            : null;

    // Rendered once. The styles come from a `const`, and the render takes no
    // argument, so every call returned the same text.
    private static readonly string InstantStyles =
        Analysis.HostInstantFormats.RenderCSharpStyles(EmittedFrameworkTypeNames.DateTimeStyles);

    /// <summary>
    /// Whether <paramref name="csType"/> is a host type the scalar ABI
    /// produces. DERIVED from <see cref="MapType"/> over the built-in
    /// vocabulary rather than restated, so a scalar that gains a row cannot be
    /// missed here.
    /// <para>
    /// A name with no ABI row is not in this image. <c>Byte</c> remains outside
    /// because its <c>byte</c> spelling is an emission concern in
    /// <see cref="MapType"/>, not a scalar-fit policy row. The image distinguishes
    /// a stated host mapping from a name that only needs a capture-proof C# spelling.
    /// </para>
    /// </summary>
    public static bool IsHostScalarType(string csType) =>
        HostScalarTypes.Contains(csType)
        && !Analysis.Capabilities.Declared.Any(capability =>
            Analysis.Capabilities.DeclaredType(capability) is { } type
            && Analysis.Capabilities.IsCapabilityOnlyType(type.Name)
            && string.Equals(MapType(type.Name), csType, System.StringComparison.Ordinal));

    /// <summary>
    /// The built-in TRULIC names the scalar ABI lowers to a different host
    /// type. This is the other side of <see cref="IsHostScalarType"/>, off the
    /// same walk.
    /// <para>
    /// Published so a gate can DERIVE its operand axis from the vocabulary
    /// rather than seed it by hand. A hand-written seed filtered by this
    /// predicate returns no more than a subset of the seed. A name that gains
    /// an ABI row then stays invisible until someone edits the list. That
    /// enumeration is what a derived axis exists to remove.
    /// </para>
    /// </summary>
    public static System.Collections.Generic.IReadOnlyList<string> HostMappedScalarNames =>
        HostMapped.Where(name => !Analysis.Capabilities.IsCapabilityOnlyType(name)).ToArray();

    private static readonly System.Collections.Generic.List<string> HostMapped = new();

    private static readonly System.Collections.Generic.HashSet<string> HostScalarTypes =
        BuildHostScalarTypes();

    // One walk, both directions: the Trulic names on one side and the host
    // types they lower to on the other.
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

    /// <summary>
    /// Resolves a TypeRef to its C# string representation. When
    /// <paramref name="context"/> is supplied, a reference to a trait name
    /// resolves to its emitted interface (<c>Billable</c> → <c>IBillable</c>).
    /// </summary>
    public static string ResolveType(TypeRef typeRef, EmitContext? context = null) =>
        ResolveType(typeRef, context, qualifyUserHead: null);

    /// <summary>
    /// <see cref="ResolveType(TypeRef, EmitContext?)"/> with a spelling hook
    /// for USER-typed heads: <paramref name="qualifyUserHead"/> is consulted
    /// for every component of the TypeRef — the head and each nested type
    /// argument alike — and a non-null answer replaces the bare name (e.g. a
    /// <c>global::</c>-qualified spelling for a type the emitting file has no
    /// <c>using</c> for). A null answer keeps the standard mapping, so a
    /// caller with no opinion produces byte-identical output to the plain
    /// overload. Built-in heads (<c>Option</c>/<c>Result</c>/<c>List</c>/
    /// <c>Map</c>, primitives) are offered too; a scope-driven qualifier
    /// naturally declines them because no module declares the name. The one
    /// case list lives here so a qualified spelling can never disagree with
    /// the unqualified one about what a TypeRef means.
    /// </summary>
    public static string ResolveType(
        TypeRef typeRef, EmitContext? context, Func<string, string?>? qualifyUserHead)
    {
        string Recurse(TypeRef t) => ResolveType(t, context, qualifyUserHead);

        // The binder owns identity. Emit that identity before consulting text
        // mappings so imported declarations and same-spelled built-ins cannot
        // capture one another.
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

    /// <summary>Emits a type head resolved in the current module scope.</summary>
    internal static string ResolveTypeName(string name) => ResolveType(TypeRef.Simple(name));

    internal static TypeRef? ResolveMemberType(TypeRef ownerType, string memberName)
    {
        var owner = _typeAnalysis?.BindType(ownerType);
        return owner is null ? null : _typeAnalysis!.MemberTypeOf(owner, memberName)?.Type;
    }

    /// <summary>
    /// Adds every declared type identity reachable through an alias to an
    /// emitted head-name map. This includes declared generic arguments of the
    /// terminal type. The binder owns both the alias walk and each component's
    /// module identity.
    /// </summary>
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

    /// <summary>Emits a declaration whose binder-owned module identity is known.</summary>
    internal static string ResolveDeclaredTypeName(string moduleName, string name)
    {
        if (string.Equals(moduleName, Analysis.VariantDomains.BuiltInModule, StringComparison.Ordinal))
            return MapType(name);
        var emittedName = name;
        if (_typeNamespaces is not null && _typeNamespaces.TryGetValue(moduleName, out var resolved))
            return $"global::{resolved}.{emittedName}";
        return $"global::{moduleName}.{emittedName}";
    }

    /// <summary>
    /// Emits a declaration identity for the active output file. Domain files
    /// retain local spellings; manifests and foreign declarations use their
    /// explicit namespace.
    /// </summary>
    internal static string ResolveEmissionTypeName(string moduleName, string name) =>
        !_qualifyCurrentModuleTypes
        && string.Equals(moduleName, _typeAnalysis?.Module.Name, StringComparison.Ordinal)
            ? ResolveTypeName(name)
            : ResolveDeclaredTypeName(moduleName, name);

    internal static string ResolveBoundType(
        Analysis.BoundType type,
        Func<string, string?> declaringNamespace)
        => RenderBoundType(type, declaringNamespace, qualifyCurrentModule: true, qualifyUserHead: null);

    internal static string ResolveBoundType(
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
                (qualifyUserHead?.Invoke(parameter.Name) ?? parameter.Name) + arguments,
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
        if (!qualifyCurrentModule && isCurrentModule)
            return (qualifyUserHead?.Invoke(declared.Name) ?? emittedName) + arguments;

        var targetNamespace = declaringNamespace(declared.ModuleName) ?? declared.ModuleName;
        return $"global::{targetNamespace}.{emittedName}{arguments}";
    }

    /// <summary>
    /// The C# value type a contextual capability lowers to. The set is closed
    /// (Moment/CauseId); <c>object</c> is an unreachable fallback. <c>Seed</c>
    /// is not a capability (withdrawn per ADR-0017 — its only documented
    /// consumption API never existed).
    /// </summary>
    public static string MapCapabilityType(string capability) => capability switch
    {
        "Moment" => EmittedFrameworkTypeNames.DateTimeOffset,
        "CauseId" => EmittedFrameworkTypeNames.Guid,
        "Collation" => EmittedTypeNames.Collation,
        _ => "object"
    };

    /// <summary>
    /// The C# parameter for a capability: a <b>required, non-nullable</b>
    /// parameter the host must supply (ADR-0011). Codegen never manufactures a
    /// default for an omitted capability — <c>UtcNow</c>/<c>NewGuid()</c> are
    /// host-boundary policy, not kernel decisions — so omitting one is a C#
    /// compile error in the host rather than a silent non-deterministic value.
    /// The name is keyword-escaped so a capability whose camel-cased name
    /// collides with a C# keyword still binds to a valid identifier.
    /// </summary>
    public static string CapabilityParameter(string capability) =>
        $"{MapCapabilityType(capability)} {EscapeCSharpIdentifier(ToCamelCase(capability))}";

    /// <summary>The C# identifier a function/transition body references for a
    /// capability: the required parameter itself, camel-cased and
    /// keyword-escaped (ADR-0011 removed the injected-default local).</summary>
    public static string CapabilityReference(string capability) =>
        EscapeCSharpIdentifier(ToCamelCase(capability));

    /// <summary>
    /// The IDE-hover description for a capability parameter (#418). The
    /// strings intentionally carry <c>&lt;c&gt;</c> markup (the capability
    /// set is closed, so there is no injection risk) and must not be routed
    /// through <see cref="EscapeXmlText"/>. Each explains the capability's
    /// role and that the host must supply the value — capabilities are
    /// required, non-nullable parameters with no manufactured default
    /// (ADR-0011), so the docs must not promise one.
    /// </summary>
    public static string CapabilityDoc(string capability) => capability switch
    {
        "Moment" => "<c>Moment</c> capability: the frozen UTC instant for this operation. A required host-supplied value — the domain never reads the clock itself (ADR-0011).",
        "CauseId" => "<c>CauseId</c> capability: the correlation id linking any emitted events back to their cause. A required host-supplied value — the domain never generates identity itself (ADR-0011).",
        _ => $"<c>{capability}</c> capability: a required host-supplied value (ADR-0011).",
    };

    /// <summary>
    /// The runtime helpers emitted code names, spelled with <c>global::</c>.
    ///
    /// <para>A domain declaration can carry either of these names, and in the
    /// position the helper is written the domain name WINS: a record's own
    /// member wins over a type name inside that record, and a declared type
    /// wins over a <c>using</c> inside the module's namespace. Either way legal
    /// Trulic emits C# that does not compile, so every emitter names them from
    /// the root — the records here, and the manifest's comparison sites.</para>
    /// </summary>
    internal const string RuntimeEquality = EmittedTypeNames.TrulicEquality;

    /// <inheritdoc cref="RuntimeEquality"/>
    internal const string RuntimeRender = EmittedTypeNames.TrulicRender;

    /// <inheritdoc cref="RuntimeEquality"/>
    internal const string RuntimeOrdering = EmittedTypeNames.TrulicOrdering;

    /// <summary>
    /// The ordering of two emitted values: <c>TrulicOrdering.Compare(a, b)</c>,
    /// which a caller reads against zero. <paramref name="type"/> gives the
    /// comparison an explicit type argument; null lets C# infer it from the
    /// operands.
    /// <para>Every emitter writes an ordering through this method, so the
    /// emitted call has one spelling and one runtime target (#906).
    /// <c>OrderingSeamConvergenceTests</c> reads the emitters' own literals to
    /// hold that.</para>
    /// </summary>
    internal static string OrderingCall(string? type, string left, string right) =>
        type is null
            ? $"{RuntimeOrdering}.Compare({left}, {right})"
            : $"{RuntimeOrdering}.Compare<{type}>({left}, {right})";

    /// <summary>
    /// The ordering above as a comparer, for an emitted host API that takes
    /// one (<c>OrderBy</c>, a sorted map).
    /// </summary>
    internal static string OrderingComparer(string type) =>
        $"{RuntimeOrdering}.ComparerOf<{type}>()";

    /// <summary>
    /// Emits <c>Equals</c> and <c>GetHashCode</c> comparing <paramref name="members"/>
    /// by VALUE, for a record type named <paramref name="fullName"/>.
    ///
    /// <para>A record's synthesized equality compares each member with
    /// <c>EqualityComparer&lt;T&gt;.Default</c>, which a member of an
    /// unconstrained type parameter cannot reach through <c>==</c>. Routing
    /// every member through <c>TrulicEquality</c> puts the rule in one place,
    /// and recursion is free: a composite member's own <c>Equals</c> arrives
    /// back here.</para>
    ///
    /// <para>Emitted for every record. Each one gets the same <c>Equals</c> and
    /// <c>GetHashCode</c>, so the rule holds by construction and no member's
    /// type is inspected to reach it.</para>
    /// </summary>
    /// <param name="derived">Whether the record has a base RECORD, whose
    /// <c>Equals</c> carries the equality-contract test that keeps two variants
    /// of one union distinct.</param>
    public static void EmitValueEquality(
        StringBuilder sb, string fullName, IReadOnlyList<string> members, bool derived,
        string indent = "    ")
    {
        if (sb is null) throw new ArgumentNullException(nameof(sb));
        if (members is null) throw new ArgumentNullException(nameof(members));

        var body = indent + "    ";
        sb.AppendLine($"{indent}public bool Equals({fullName}? other)");
        sb.AppendLine($"{indent}{{");
        sb.AppendLine($"{body}if (other is null) return false;");
        sb.AppendLine($"{body}if (object.ReferenceEquals(this, other)) return true;");
        var conditions = members.Select(m => $"{RuntimeEquality}.AreEqual(this.{m}, other.{m})").ToList();
        if (derived) conditions.Insert(0, "base.Equals(other)");
        sb.AppendLine(conditions.Count > 0
            ? $"{body}return {string.Join($"\n{body}    && ", conditions)};"
            : $"{body}return true;");
        sb.AppendLine($"{indent}}}");
        sb.AppendLine();

        sb.AppendLine($"{indent}public override int GetHashCode()");
        sb.AppendLine($"{indent}{{");
        sb.AppendLine(derived ? $"{body}var hash = base.GetHashCode();" : $"{body}var hash = 17;");
        foreach (var member in members)
            sb.AppendLine($"{body}hash = unchecked((hash * 31) + {RuntimeEquality}.HashOf(this.{member}));");
        sb.AppendLine($"{body}return hash;");
        sb.AppendLine($"{indent}}}");
        sb.AppendLine();
    }

    /// <summary>
    /// Emits the record's <c>PrintMembers</c> so each member renders through
    /// <c>TrulicRender</c>. A <c>Bytes</c> member otherwise renders as its type
    /// name, which makes a failing row report an actual and an expected that
    /// read the same (ADR-0020). Rendering prints EVERY member, including an
    /// entity's non-identity fields — equality is the domain's question, and
    /// what to show a reader is not.
    /// </summary>
    /// <param name="derived">Whether the record has a base RECORD, which
    /// already declares the virtual this one overrides.</param>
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

    // -----------------------------------------------------------------------
    // Instant normalization at a generated ingress
    // -----------------------------------------------------------------------

    /// <summary>
    /// The expression that normalizes <paramref name="expr"/> to UTC, or null
    /// when <paramref name="type"/> carries no instant a generated ingress can
    /// reach.
    ///
    /// <para>Every public member a Trulic emitter generates normalizes a
    /// <c>DateTimeOffset</c> input to UTC (the ADR "Host instants must carry
    /// their own offset"). <c>ToUniversalTime</c> reads the value's OWN offset
    /// and never the machine's, so a <c>+02:00</c> input becomes the same
    /// instant at offset zero on every machine. That is what makes "a stored
    /// instant has offset zero" a real invariant rather than a convention: a
    /// <c>shape</c> constructor is public, so a host reaches the domain without
    /// passing a boundary parser.</para>
    ///
    /// <para>The recursion terminates at the OTHER generated types rather than
    /// descending into them. A field typed by a <c>shape</c>, an
    /// <c>entity</c>, a <c>union</c> or an alias holds a value that was built
    /// through that type's own ingress, which normalized it there — so
    /// re-normalizing here would be work with no observable, and the rule stays
    /// one rule. What genuinely declines is a type PARAMETER: <c>Batch&lt;T&gt;</c>
    /// cannot name <c>ToUniversalTime</c> on a <c>T</c>, so an instant reaches
    /// storage un-normalized through a generic instantiation. That gap is
    /// stated in §3.1 and pinned by a test.</para>
    /// </summary>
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

        return type.Name switch
        {
            "Option" => $"{expr}.Map(static {item} => {inner})",
            "List" => $"{EmittedTypeNames.TrulicList}.Of<{ResolveType(element)}>("
                      + $"{expr}.Select(static {item} => {inner}).ToArray())",
            _ => $"{EmittedTypeNames.TrulicMap}.Of<{ResolveType(type.TypeArgs[0])}, {ResolveType(element)}>("
                 + $"{expr}.Select(static __e{depth} => (__e{depth}.Key, "
                 + $"{NormalizeInstantExpr(element, $"__e{depth}.Value", depth + 1)})).ToArray())",
        };
    }

    /// <summary>
    /// Emits, for each field that carries an instant, the property that
    /// normalizes it — replacing the positional record's auto-property. The
    /// explicit backing field is what makes the normalization cover the
    /// <c>with</c> expression and the object initializer as well as the
    /// constructor: an <c>init</c> auto-property would normalize only the
    /// constructor's value, and <c>with { At = … }</c> assigns the accessor
    /// directly.
    /// </summary>
    public static void EmitInstantNormalization(
        StringBuilder sb, IReadOnlyList<FieldDecl> fields, string indent = "    ")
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
                $"{indent}public {csType} {field.Name} {{ get => {backing}; "
                + $"init => {backing} = {fromValue}; }}");
            sb.AppendLine();
        }
    }

    /// <summary>
    /// Emits the statements that normalize a generated method's instant-bearing
    /// parameters, for the parameter ingresses no record property covers: a
    /// <c>pure</c> / <c>contextual</c> function, a <c>Moment</c> capability, a
    /// transition entry, and an alias <c>Validate</c>. Assigning the parameter
    /// in place keeps the emitted public signature — the parameter name is the
    /// host API — and puts the normalized value in scope for the whole body,
    /// including the verification binding records.
    /// </summary>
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

    /// <summary>
    /// The same normalization for a capability parameter, keyed on the C# type
    /// the capability lowers to rather than on its name — so a future
    /// capability that lowers to a <c>DateTimeOffset</c> is covered with no
    /// edit here. <c>Moment</c> is the only one today (ADR-0011).
    /// </summary>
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

    /// <summary>Standard using directives for generated files.</summary>
    public static string EmitUsings() =>
        """
        using System.Linq;
        using Trulic.Runtime;
        """;

    /// <summary>
    /// Wraps source in a file-scoped namespace. The
    /// <c>&lt;auto-generated/&gt;</c> header marks the file as generated so the
    /// host compiler suppresses analyzer diagnostics on it.
    /// </summary>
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

    /// <summary>
    /// Emits an XML doc comment if doc is present. Each line is routed through
    /// <see cref="EscapeXmlText"/> (#466): a trait / trait-field doc containing
    /// <c>&lt;</c>, <c>&gt;</c>, or <c>&amp;</c> (e.g. <c>Applies when Total
    /// &lt; 100</c> or <c>List&lt;T&gt;</c>) would otherwise produce malformed
    /// generated XML docs — CS1570 warnings in consuming projects with doc
    /// generation and broken IntelliSense tooltips.
    /// </summary>
    public static string EmitDocComment(DocComment? doc, string indent = "")
    {
        if (doc is null) return "";
        var lines = doc.Text.Split('\n');
        var result = $"{indent}/// <summary>\n";
        foreach (var line in lines)
            result += $"{indent}/// {EscapeXmlText(line.Trim())}\n";
        result += $"{indent}/// </summary>\n";
        return result;
    }

    /// <summary>
    /// Emits an XML doc comment for a function, combining its <c>///</c>
    /// summary (if any) with a <c>&lt;remarks&gt;</c> block that lists every
    /// verify-block assertion as a bullet item. This is the "Verified
    /// Behavior" injection the language reference describes at §2.2.3 — it
    /// surfaces the domain tests alongside the signature in IDE IntelliSense
    /// so consumers see what the function is asserted to do, not just its
    /// shape.
    /// </summary>
    public static string EmitFunctionXmlDoc(
        DocComment? doc,
        IReadOnlyList<VerifyBlock> verifyBlocks,
        string indent = "",
        IReadOnlyList<string>? capabilities = null)
    {
        var sb = new StringBuilder();

        if (doc is not null)
        {
            // `<summary>` bodies are XML, so any `<`, `>`, or `&` in the
            // source doc comment (e.g. `List<T>`, `A & B`) has to be escaped
            // or the generated C# XML doc becomes invalid and breaks the
            // host compilation.
            sb.AppendLine($"{indent}/// <summary>");
            foreach (var line in doc.Text.Split('\n'))
                sb.AppendLine($"{indent}/// {EscapeXmlText(line.Trim())}");
            sb.AppendLine($"{indent}/// </summary>");
        }

        // Capability parameters (#418): contextual functions receive an injected
        // nullable-optional per ambient capability. Document each so IDE hover
        // explains what `moment`/`causeId`/`seed` are and how they're supplied,
        // rather than leaving a bare `DateTimeOffset moment = default` unexplained.
        if (capabilities is { Count: > 0 })
        {
            foreach (var cap in capabilities)
                sb.AppendLine(
                    $"{indent}/// <param name=\"{ToCamelCase(cap)}\">{CapabilityDoc(cap)}</param>");
        }

        if (verifyBlocks.Count == 0)
            return sb.ToString();

        sb.AppendLine($"{indent}/// <remarks>");
        sb.AppendLine($"{indent}/// <para><strong>Verified behavior:</strong></para>");
        sb.AppendLine($"{indent}/// <list type=\"bullet\">");
        foreach (var block in verifyBlocks)
        {
            if (block.Assertions.Count == 0)
            {
                sb.AppendLine($"{indent}///   <item><description>{EscapeXmlText(block.Name)}</description></item>");
                continue;
            }
            foreach (var assertion in block.Assertions)
            {
                var body = $"{EscapeXmlText(block.Name)}: {EscapeXmlText(FormatVerifyAssertionForDoc(assertion))}";
                sb.AppendLine($"{indent}///   <item><description>{body}</description></item>");
            }
        }
        sb.AppendLine($"{indent}/// </list>");
        sb.AppendLine($"{indent}/// </remarks>");

        return sb.ToString();
    }

    private static string FormatVerifyAssertionForDoc(VerifyAssertion assertion)
    {
        var inputs = string.Join(", ", assertion.Inputs.Select(TrulicExpressionFormatter.Format));
        var inputBlock = assertion.Inputs.Count == 1 ? inputs : $"({inputs})";
        // Shared formatter keeps the XML `<remarks>` bullets and the
        // committed Markdown renderings in lockstep without creating a
        // Markdown→XML code dependency.
        return $"{inputBlock} {VerifyExpectationFormatter.Format(assertion.Expected)}";
    }

    /// <summary>
    /// Emits a module's <c>rationale</c> block as the <c>&lt;remarks&gt;</c> of
    /// the module's functions class, one <c>&lt;para&gt;</c> per blank-line
    /// separated paragraph (#923). An empty block emits nothing.
    /// </summary>
    public static string EmitRationaleXmlDoc(RationaleBlock? rationale)
    {
        if (rationale is null || string.IsNullOrWhiteSpace(rationale.Text)) return "";
        var sb = new StringBuilder();
        sb.AppendLine("/// <remarks>");
        sb.AppendLine("/// <para><strong>Rationale:</strong></para>");
        var paragraph = new List<string>();
        foreach (var line in rationale.Text.Split('\n').Append(""))
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                paragraph.Add(line.TrimEnd());
                continue;
            }
            if (paragraph.Count == 0) continue;
            AppendXmlDocText(sb, "", "<para>", string.Join("\n", paragraph), "</para>");
            paragraph.Clear();
        }
        sb.AppendLine("/// </remarks>");
        return sb.ToString();
    }

    /// <summary>
    /// Emits an XML doc block for a non-function declaration, combining its
    /// <c>///</c> summary (if any) with a <c>&lt;remarks&gt;</c> block of
    /// labelled sections. Mirrors the layout
    /// <see cref="EmitFunctionXmlDoc"/> uses for verified-behavior lists, so
    /// types, shapes, entities, unions, and errors all surface the same kind
    /// of context (constraints, examples, identity, transitions, variants) in
    /// IDE IntelliSense as functions do for their verify blocks.
    /// </summary>
    internal static string EmitXmlDocWithRemarks(
        DocComment? doc,
        IReadOnlyList<RemarksSection> sections,
        string indent = "")
    {
        var sb = new StringBuilder();

        if (doc is not null)
        {
            sb.AppendLine($"{indent}/// <summary>");
            foreach (var line in doc.Text.Split('\n'))
                sb.AppendLine($"{indent}/// {EscapeXmlText(line.Trim())}");
            sb.AppendLine($"{indent}/// </summary>");
        }

        // Filter out empty sections so callers can pass everything they
        // *might* want to emit and let the helper decide. Bullet sections
        // with no items add no value in the IDE and a stray empty
        // <list> renders awkwardly in some doc viewers.
        var nonEmpty = sections
            .Where(s => s switch
            {
                RemarksInlineSection => true,
                RemarksBulletSection b => b.Bullets.Count > 0,
                _ => false,
            })
            .ToList();
        if (nonEmpty.Count == 0) return sb.ToString();

        sb.AppendLine($"{indent}/// <remarks>");
        foreach (var section in nonEmpty)
        {
            switch (section)
            {
                case RemarksInlineSection inline:
                    var value = inline.ValueIsCode
                        ? $"<c>{EscapeXmlText(inline.Value)}</c>"
                        : EscapeXmlText(inline.Value);
                    sb.AppendLine($"{indent}/// <para><strong>{EscapeXmlText(inline.Label)}:</strong> {value}</para>");
                    break;
                case RemarksBulletSection bullets:
                    sb.AppendLine($"{indent}/// <para><strong>{EscapeXmlText(bullets.Label)}:</strong></para>");
                    sb.AppendLine($"{indent}/// <list type=\"bullet\">");
                    foreach (var bullet in bullets.Bullets)
                    {
                        var prefix = bullet.CodeFragment is null
                            ? ""
                            : bullet.Description.Length == 0
                                ? $"<c>{EscapeXmlText(bullet.CodeFragment)}</c>"
                                : $"<c>{EscapeXmlText(bullet.CodeFragment)}</c> — ";
                        AppendXmlDocText(
                            sb,
                            indent,
                            $"  <item><description>{prefix}",
                            bullet.Description,
                            "</description></item>");
                    }
                    sb.AppendLine($"{indent}/// </list>");
                    break;
            }
        }
        sb.AppendLine($"{indent}/// </remarks>");

        return sb.ToString();
    }

    internal static void AppendXmlDocText(
        StringBuilder sb,
        string indent,
        string prefix,
        string text,
        string suffix)
    {
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var before = i == 0 ? prefix : "";
            var after = i == lines.Length - 1 ? suffix : "";
            sb.AppendLine($"{indent}/// {before}{EscapeXmlText(lines[i].TrimEnd('\r'))}{after}");
        }
    }

    /// <summary>Renders a single <c>condition rejects target — because</c>
    /// bullet for the "Constraints" section of a type / shape / entity.</summary>
    public static string FormatCheckClauseForDoc(CheckClause check)
    {
        var condition = TrulicExpressionFormatter.Format(check.Condition);
        var rejection = TrulicExpressionFormatter.Format(check.RejectsExpr);
        var head = $"{condition} rejects {rejection}";
        return check.Because is null ? head : $"{head} — {check.Because}";
    }

    /// <summary>
    /// Escapes a string for safe inclusion inside an XML text node (e.g. a
    /// <c>&lt;description&gt;</c> body). Delegates to
    /// <see cref="System.Security.SecurityElement.Escape"/>: it covers
    /// <c>&amp;</c>, <c>&lt;</c>, <c>&gt;</c>, <c>"</c>, and <c>'</c>
    /// identically to a hand-written escape, and is the canonical helper
    /// for this job in the BCL.
    /// <para>
    /// XML escape is intentionally non-idempotent: a source <c>&amp;amp;</c>
    /// re-escapes to <c>&amp;amp;amp;</c> because the runtime representation
    /// is the five-character string <c>&amp; a m p ;</c>. That's correct
    /// round-trip behavior — the escape collapses when the XML doc is
    /// parsed by a consumer.
    /// </para>
    /// </summary>
    internal static string EscapeXmlText(string text) =>
        // C# ends a `///` line at U+2028, U+2029 and U+0085 too, so a raw one
        // turns the rest of the line into code; a character reference keeps it.
        System.Security.SecurityElement.Escape(text)
            .Replace("\u2028", "&#x2028;")
            .Replace("\u2029", "&#x2029;")
            .Replace("\u0085", "&#x85;");

    /// <summary>
    /// Resolves a transition target expression to its variant name.
    /// Handles bare identifiers (<c>Active</c>), qualified identifiers
    /// (<c>OrderStatus.Active</c>), and constructor calls
    /// (<c>Cancelled(reason)</c> or <c>OrderStatus.Cancelled(reason)</c>)
    /// by unwrapping the <see cref="CallExpr"/> and recursing on its target.
    /// Returns <c>"Unknown"</c> for shapes the emitters cannot render.
    /// Used by both <see cref="MermaidEmitter"/> and
    /// <see cref="DocumentationJsonEmitter"/> so their target resolution stays
    /// consistent.
    /// </summary>
    public static string ResolveVariantName(AstNode? target) => target switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr qid when qid.Parts.Count > 0 => qid.Parts[qid.Parts.Count - 1],
        CallExpr call => ResolveVariantName(call.Target),
        _ => "Unknown",
    };

    /// <summary>Converts a Trulic operator to C#.</summary>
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

    /// <summary>
    /// C# reserved and contextual keywords that must be prefixed with <c>@</c> when
    /// used as identifiers (e.g. lambda parameters). Includes contextual keywords
    /// like <c>async</c>, <c>await</c>, <c>var</c>, and <c>yield</c> that are
    /// significant in certain C# syntax positions.
    /// </summary>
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

    /// <summary>Escapes an identifier with <c>@</c> if it conflicts with a C# keyword.</summary>
    public static string EscapeCSharpIdentifier(string name) =>
        CSharpKeywords.Contains(name) ? $"@{name}" : name;

    /// <summary>
    /// The nested backing-record type for a union/error variant (#402). Variant
    /// backing records are emitted under a nested <c>Variants</c> holder so the
    /// declared name stays free for the public factory member, so a type pattern
    /// or <c>is</c> check must name <c>Union.Variants.Name</c> rather than the
    /// declared <c>Union.Name</c>. Inserts <c>.Variants</c> before the final
    /// segment: <c>OrderError.NotFound</c> → <c>OrderError.Variants.NotFound</c>,
    /// and a bare <c>NotFound</c> → <c>Variants.NotFound</c>.
    /// </summary>
    public static string VariantBackingType(string qualifiedVariant)
    {
        var lastDot = qualifiedVariant.LastIndexOf('.');
        return lastDot < 0
            ? $"Variants.{qualifiedVariant}"
            : $"{qualifiedVariant[..lastDot]}.Variants.{qualifiedVariant[(lastDot + 1)..]}";
    }

    /// <summary>Converts first character to lowercase for parameter names.</summary>
    public static string ToCamelCase(string name) =>
        string.IsNullOrEmpty(name) ? name : char.ToLowerInvariant(name[0]) + name[1..];

    /// <summary>Converts first character to uppercase for type/property names.</summary>
    public static string ToPascalCase(string name) =>
        string.IsNullOrEmpty(name) ? name : char.ToUpperInvariant(name[0]) + name[1..];

    /// <summary>
    /// Emits C# attribute syntax for a list of Trulic tags applied to a
    /// <b>shape/entity field</b> (a record positional parameter). Produces a
    /// unified <c>[property: TrulicTag("Name", Propagates=..., Blocks=...)]</c>
    /// attribute (for runtime governance inspection) plus a per-tag attribute
    /// instance for typed construction. Used by both shape and entity emitters
    /// so tagged fields carry identical metadata regardless of whether the host
    /// type is a shape or entity.
    /// <para>
    /// The <c>property:</c> target is required: the field lowers to a record
    /// positional parameter where a bare attribute would bind to the parameter
    /// (not the generated property), and the tag attribute is not valid there.
    /// </para>
    /// </summary>
    public static string EmitFieldTagAttributes(
        IReadOnlyList<TagApplication> tags,
        IReadOnlyDictionary<string, TagDecl>? tagDecls = null) =>
        EmitTagAttributes(tags, tagDecls, "property");

    /// <summary>
    /// Emits C# attribute syntax for a list of Trulic tags applied to a
    /// <b>function/transition parameter</b>. Governance-relevant tags
    /// (e.g. <c>@PII</c>) must surface on parameters as well as shape fields,
    /// so a host enforcing PII handling can reflect over both — the "surface
    /// in host artifacts" contract. This emits the <b>same</b> attribute payload as
    /// <see cref="EmitFieldTagAttributes"/>, differing only in the attribute
    /// target (<c>param:</c> — a method parameter is not a positional record
    /// property), so field and parameter governance metadata stay byte-for-byte
    /// consistent.
    /// </summary>
    public static string EmitParameterTagAttributes(
        IReadOnlyList<TagApplication> tags,
        IReadOnlyDictionary<string, TagDecl>? tagDecls = null) =>
        EmitTagAttributes(tags, tagDecls, "param");

    /// <summary>
    /// Shared core for <see cref="EmitFieldTagAttributes"/> and
    /// <see cref="EmitParameterTagAttributes"/>. <paramref name="target"/> is
    /// the C# attribute-target keyword (<c>property</c> for record fields,
    /// <c>param</c> for method parameters); it is the only difference between
    /// the two emissions, keeping the governance payload identical.
    /// </summary>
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

            // The tag name is escaped so a tag named after a C# keyword still
            // emits a valid attribute usage.
            var attrName = _tagTypeNames is not null
                && _tagTypeNames.TryGetValue(t.Name, out var resolvedTag)
                    ? resolvedTag
                    : EscapeCSharpIdentifier(t.Name);
            if (t.Args.Count == 0)
                parts.Add($"[{target}: {attrName}]");
            else
            {
                // #502: the emitted tag attribute declares a primary
                // constructor whose parameters are the tag's fields in
                // declaration order, with get-only properties — so the
                // arguments must be positional constructor arguments in that
                // order. Named property-assignment args (`Team = "x"`)
                // targeted the get-only properties (CS0617/CS7036).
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

/// <summary>One labelled section inside an XML <c>&lt;remarks&gt;</c> block.
/// Implementations cover the two visual shapes the emitters need: a single
/// inline value (e.g. <c>Identity: Id</c>) and a labelled bullet list (e.g.
/// <c>Constraints:</c> followed by per-check bullets).</summary>
internal abstract record RemarksSection(string Label);

/// <summary>A one-line section like <c>&lt;para&gt;&lt;strong&gt;Identity:&lt;/strong&gt;
/// &lt;c&gt;Id&lt;/c&gt;&lt;/para&gt;</c>. When <see cref="ValueIsCode"/> is
/// true the value is wrapped in <c>&lt;c&gt;…&lt;/c&gt;</c> so it renders as
/// inline code in IDE tooltips.</summary>
internal sealed record RemarksInlineSection(
    string Label,
    string Value,
    bool ValueIsCode = true) : RemarksSection(Label);

/// <summary>A section rendered as a labelled bullet list. Each bullet's
/// optional <see cref="RemarkBullet.CodeFragment"/> is wrapped in
/// <c>&lt;c&gt;…&lt;/c&gt;</c> and joined with the description by an em-dash,
/// matching the format the verified-behavior list already uses for
/// functions.</summary>
internal sealed record RemarksBulletSection(
    string Label,
    IReadOnlyList<RemarkBullet> Bullets) : RemarksSection(Label);

/// <summary>A single bullet inside a <see cref="RemarksBulletSection"/>.
/// Either the code fragment or the description may be empty; both are XML-
/// escaped before emission.</summary>
internal sealed record RemarkBullet(string? CodeFragment, string Description);
