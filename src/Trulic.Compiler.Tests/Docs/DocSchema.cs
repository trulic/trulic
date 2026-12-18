using System.Collections;
using System.ComponentModel;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Trulic.Compiler.Docs;

namespace Trulic.Compiler.Tests.Docs;

/// <summary>
/// Generates <c>docs/spec/doc-artifact.schema.json</c> from the
/// <see cref="DocSystem"/> records (#1381). It reads the serializer's own
/// contract (<see cref="DocJson.Options"/>), so the schema names exactly the
/// properties <c>docs.json</c> writes, in the order it writes them. A
/// property is required unless it is <see cref="DocOptionalAttribute"/> or
/// left out when null; a <see cref="DescriptionAttribute"/> becomes its
/// description, and a <see cref="DocConstAttribute"/> its one value. An
/// integer is never negative unless it is <see cref="DocSignedAttribute"/>;
/// <see cref="DocRangeAttribute"/>, <see cref="DocNonEmptyAttribute"/>,
/// <see cref="DocNonEmptyTextAttribute"/> and <see cref="DocPatternAttribute"/>
/// state the other bounds. Each
/// record is one <c>$defs</c> entry, named after the record without its
/// <c>Doc</c> prefix, and admits no other property; a closed set of records
/// is one entry whose <c>oneOf</c> branches its <c>kind</c> tells apart
/// (#1392). <see cref="RulesOf"/>
/// adds what one property's type cannot state: which values a property
/// takes on one record, and which properties go together.
/// </summary>
internal static class DocSchema
{
    private const string Id = "https://trulic.dev/spec/doc-artifact.schema.json";

    private static readonly NullabilityInfoContext Nullability = new();

    private static readonly JsonSerializerOptions Written = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The schema, as the committed file holds it.</summary>
    public static string Generate()
    {
        var definitions = new SortedDictionary<string, Type>(StringComparer.Ordinal);
        var root = ObjectSchema(typeof(DocSystem), definitions);
        var built = new SortedDictionary<string, object>(StringComparer.Ordinal);
        // Each definition can name further records; build until none is new.
        while (definitions.Keys.FirstOrDefault(name => !built.ContainsKey(name)) is { } next)
            built[next] = ObjectSchema(definitions[next], definitions);

        var document = new Dictionary<string, object>
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["$id"] = Id,
            ["title"] = "Trulic Documentation Artifact",
        };
        foreach (var (key, value) in root)
            document[key] = value;
        document["$defs"] = built;

        return JsonSerializer.Serialize(document, Written).Replace("\r\n", "\n") + "\n";
    }

    private static Dictionary<string, object> ObjectSchema(Type type, SortedDictionary<string, Type> definitions)
    {
        var info = DocJson.Options.GetTypeInfo(type);
        if (info.Kind != JsonTypeInfoKind.Object)
            throw new InvalidOperationException($"{type.Name} is not an object of the model.");
        if (info.PolymorphismOptions is { } closed)
            return ClosedSetSchema(type, closed, definitions);
        return RecordSchema(type, info, discriminator: null, definitions);
    }

    /// <summary>
    /// A closed set of records (#1392): one <c>oneOf</c> branch for each
    /// case, told apart by its <c>kind</c>. The base type is abstract and
    /// only its nested cases derive from it, so the set is complete.
    /// </summary>
    private static Dictionary<string, object> ClosedSetSchema(
        Type type, JsonPolymorphismOptions closed, SortedDictionary<string, Type> definitions)
    {
        if (!type.IsAbstract || closed.TypeDiscriminatorPropertyName != "kind")
            throw new InvalidOperationException($"{type.Name} is a closed set: an abstract record told apart by `kind`.");
        var cases = type.GetNestedTypes().Where(nested => nested.IsSubclassOf(type)).ToList();
        if (cases.Count != closed.DerivedTypes.Count || cases.Any(c => closed.DerivedTypes.All(d => d.DerivedType != c)))
            throw new InvalidOperationException($"{type.Name} lists {closed.DerivedTypes.Count} kinds for {cases.Count} nested cases.");

        var schema = new Dictionary<string, object>();
        if (type.GetCustomAttribute<DescriptionAttribute>() is { } description)
            schema["description"] = description.Description;
        schema["oneOf"] = closed.DerivedTypes
            .Select(derived => RecordSchema(derived.DerivedType, DocJson.Options.GetTypeInfo(derived.DerivedType),
                (string)derived.TypeDiscriminator!, definitions))
            .ToList();
        return schema;
    }

    private static Dictionary<string, object> RecordSchema(
        Type type, JsonTypeInfo info, string? discriminator, SortedDictionary<string, Type> definitions)
    {
        var schema = new Dictionary<string, object> { ["type"] = "object" };
        if (type.GetCustomAttribute<DescriptionAttribute>() is { } description)
            schema["description"] = description.Description;

        var required = new List<string>();
        var properties = new Dictionary<string, object>();
        if (discriminator is not null)
        {
            required.Add("kind");
            properties["kind"] = new Dictionary<string, object> { ["const"] = discriminator };
        }
        foreach (var property in info.Properties)
        {
            var member = (PropertyInfo)property.AttributeProvider!;
            if (member.GetCustomAttribute<JsonIgnoreAttribute>() is { Condition: JsonIgnoreCondition.Always })
                continue;
            var optional = member.IsDefined(typeof(DocOptionalAttribute), inherit: false);
            var omittedWhenNull = member.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition == JsonIgnoreCondition.WhenWritingNull;
            if (!optional && !omittedWhenNull)
                required.Add(property.Name);

            var value = Bounded(member, ValueSchema(property.PropertyType, definitions));
            // A property written as null when it holds nothing.
            if (!optional && !omittedWhenNull && Nullability.Create(member).WriteState == NullabilityState.Nullable)
                value = new Dictionary<string, object> { ["anyOf"] = new object[] { value, new Dictionary<string, object> { ["type"] = "null" } } };
            if (member.GetCustomAttribute<DocConstAttribute>() is { } constant)
                value["const"] = constant.Value;
            if (member.GetCustomAttribute<DescriptionAttribute>() is { } said)
                value["description"] = said.Description;
            if (property.Name == "kind" && (type == typeof(DocDeclarationTarget) || type == typeof(DocReferenceEdge)))
                value["enum"] = new[] { "alias", "trait", "union", "enum", "error", "shape", "entity", "function", "const" };
            properties[property.Name] = value;
        }

        schema["required"] = required;
        schema["additionalProperties"] = false;
        schema["properties"] = properties;
        if (RulesOf(type) is { Count: > 0 } rules)
            schema["allOf"] = rules;
        return schema;
    }

    private static readonly DocVisibility[] TypeVisibility = [DocVisibility.Public, DocVisibility.Private];

    /// <summary>
    /// The rules of <paramref name="type"/> across its properties: a value
    /// set one record narrows a shared enum to, and the properties that are
    /// present together or exclude each other.
    /// </summary>
    private static List<Dictionary<string, object>> RulesOf(Type type)
    {
        if (type == typeof(DocTypeAlias) || type == typeof(DocTrait) || type == typeof(DocUnion) || type == typeof(DocEnumeration)
            || type == typeof(DocError) || type == typeof(DocShape) || type == typeof(DocEntity))
            // Only an extern is internal (#1247).
            return [OneOf(nameof(DocShape.Visibility), TypeVisibility)];
        if (type == typeof(DocFunction))
            return
            [
                When(Is(nameof(DocFunction.Kind), DocFunctionKind.Extern),
                    then: OneOf(nameof(DocFunction.Visibility), DocVisibility.Public, DocVisibility.Internal),
                    otherwise: OneOf(nameof(DocFunction.Visibility), TypeVisibility)),
                // A private function owes no row of its own (#1247).
                When(Is(nameof(DocFunction.Visibility), DocVisibility.Private),
                    then: Inside(nameof(DocFunction.Obligations),
                        Is(nameof(DocObligations.RequiredHappyPaths), 0), Is(nameof(DocObligations.HappyPaths), 0)),
                    otherwise: Inside(nameof(DocFunction.Obligations), Is(nameof(DocObligations.RequiredHappyPaths), 1))),
            ];
        if (type == typeof(DocVerification) || type == typeof(DocExampleEvidence))
            // A verify block of rows is never proven, sampled or skipped.
            return [Inside(nameof(DocVerification.Result), KindIn<ClaimResult>(
                typeof(ClaimResult.NotRun), typeof(ClaimResult.NoResult), typeof(ClaimResult.Verified),
                typeof(ClaimResult.Refused), typeof(ClaimResult.Unverified), typeof(ClaimResult.Failed)))];
        if (type == typeof(DocForallClaim))
            // A forall claim Z3 or the sampler answered is proven or sampled, never verified.
            return [Inside(nameof(DocForallClaim.Result), KindIn<ClaimResult>(
                typeof(ClaimResult.NotRun), typeof(ClaimResult.NoResult), typeof(ClaimResult.Proven), typeof(ClaimResult.Sampled),
                typeof(ClaimResult.Refused), typeof(ClaimResult.Unverified), typeof(ClaimResult.Failed), typeof(ClaimResult.Skipped)))];
        if (type == typeof(DocRequirementAnchor))
            return
            [
                When(Is(nameof(DocRequirementAnchor.Kind), DocRequirementKind.Verification),
                    then: Present(nameof(DocRequirementAnchor.Result)),
                    otherwise: Absent(nameof(DocRequirementAnchor.Result))),
            ];
        if (type == typeof(DocExpected.Compares))
            // `is`/`is not` spell `==`/`!=`; `emits` follows `==`; `tagged` follows `is`.
            return
            [
                When(Present(nameof(DocExpected.Compares.SpelledIs)),
                    then: OneOf(nameof(DocExpected.Compares.Op), DocComparison.Equal, DocComparison.NotEqual)),
                When(Present(nameof(DocExpected.Compares.Emits)),
                    then: Both(Is(nameof(DocExpected.Compares.Op), DocComparison.Equal), Absent(nameof(DocExpected.Compares.SpelledIs)))),
                When(Present(nameof(DocExpected.Compares.Tagged)),
                    then: Both(Is(nameof(DocExpected.Compares.Op), DocComparison.Equal), Is(nameof(DocExpected.Compares.SpelledIs), true))),
            ];
        if (type == typeof(DocUnionCase))
            // #1241, D8: a type case holds its type and no fields; an inline case names no type.
            return
            [
                When(Is(nameof(DocUnionCase.Kind), DocUnionCaseKind.Type),
                    then: Both(Present(nameof(DocUnionCase.Type)), Absent(nameof(DocUnionCase.Fields))),
                    otherwise: Absent(nameof(DocUnionCase.Type))),
            ];
        if (type == typeof(DocExampleAssignment))
            // A redacted value has no type to show (ADR-0017, #406).
            return
            [
                When(Inside(nameof(DocExampleAssignment.Value), KindIn<DocValue>(typeof(DocValue.Redacted))),
                    then: Absent(nameof(DocExampleAssignment.InferredType))),
            ];
        if (type == typeof(DocBuildStatus))
            return
            [
                When(Is(nameof(DocBuildStatus.Outcome), DocBuildOutcome.Passed),
                    then: Absent(nameof(DocBuildStatus.Reasons), nameof(DocBuildStatus.Diagnostics), nameof(DocBuildStatus.UnavailableModules))),
            ];
        if (type == typeof(DocUnavailableModule))
            return
            [
                When(Is(nameof(DocUnavailableModule.Kind), DocUnavailableKind.Blocked),
                    then: Present(nameof(DocUnavailableModule.BlockedBy)),
                    otherwise: Absent(nameof(DocUnavailableModule.BlockedBy))),
            ];
        return [];
    }

    /// <summary>The object's <c>kind</c> is one of <paramref name="cases"/> of the closed set <typeparamref name="TSet"/>.</summary>
    private static Dictionary<string, object> KindIn<TSet>(params Type[] cases)
    {
        var kinds = typeof(TSet).GetCustomAttributes<JsonDerivedTypeAttribute>()
            .ToDictionary(attribute => attribute.DerivedType, attribute => (string)attribute.TypeDiscriminator!);
        return new()
        {
            ["required"] = new[] { "kind" },
            ["properties"] = new Dictionary<string, object>
            {
                ["kind"] = new Dictionary<string, object> { ["enum"] = cases.Select(c => kinds[c]).ToList() },
            },
        };
    }

    private static string Json(string property) => JsonNamingPolicy.CamelCase.ConvertName(property);

    private static Dictionary<string, object> When(
        Dictionary<string, object> condition, Dictionary<string, object> then, Dictionary<string, object>? otherwise = null)
    {
        var rule = new Dictionary<string, object> { ["if"] = condition, ["then"] = then };
        if (otherwise is not null)
            rule["else"] = otherwise;
        return rule;
    }

    private static Dictionary<string, object> Both(Dictionary<string, object> first, Dictionary<string, object> second) =>
        new() { ["allOf"] = new[] { first, second } };

    /// <summary>The property is present and holds <paramref name="value"/>.</summary>
    private static Dictionary<string, object> Is(string property, object value) => new()
    {
        ["required"] = new[] { Json(property) },
        ["properties"] = new Dictionary<string, object> { [Json(property)] = new Dictionary<string, object> { ["const"] = Value(value) } },
    };

    private static Dictionary<string, object> OneOf<TEnum>(string property, params TEnum[] values) where TEnum : struct, Enum =>
        new() { ["properties"] = new Dictionary<string, object> { [Json(property)] = new Dictionary<string, object> { ["enum"] = values.Select(value => Value(value)).ToList() } } };

    private static Dictionary<string, object> Present(params string[] properties) =>
        new() { ["required"] = properties.Select(Json).ToList() };

    private static Dictionary<string, object> Absent(params string[] properties) =>
        new() { ["not"] = new Dictionary<string, object> { ["anyOf"] = properties.Select(property => Present(property)).ToList() } };

    /// <summary>The object at <paramref name="property"/> meets each of <paramref name="rules"/>.</summary>
    private static Dictionary<string, object> Inside(string property, params Dictionary<string, object>[] rules) =>
        new() { ["properties"] = new Dictionary<string, object> { [Json(property)] = new Dictionary<string, object> { ["allOf"] = rules } } };

    /// <summary><paramref name="value"/> with the bounds the model states
    /// on <paramref name="member"/>; an integer is never negative unless it
    /// is <see cref="DocSignedAttribute"/>.</summary>
    private static Dictionary<string, object> Bounded(PropertyInfo member, Dictionary<string, object> value)
    {
        if (value.GetValueOrDefault("type") is "integer" && !member.IsDefined(typeof(DocSignedAttribute), inherit: false))
        {
            var range = member.GetCustomAttribute<DocRangeAttribute>();
            value["minimum"] = range?.Minimum ?? 0;
            if (range is { Maximum: < int.MaxValue })
                value["maximum"] = range.Maximum;
        }
        if (member.IsDefined(typeof(DocNonEmptyAttribute), inherit: false))
            value["minItems"] = 1;
        if (member.IsDefined(typeof(DocNonEmptyTextAttribute), inherit: false))
            (value.GetValueOrDefault("items") as Dictionary<string, object> ?? value)["minLength"] = 1;
        if (member.GetCustomAttribute<DocPatternAttribute>() is { } pattern)
            value["pattern"] = pattern.Pattern;
        return value;
    }

    /// <summary><paramref name="value"/> as <c>docs.json</c> writes it.</summary>
    private static object Value(object value) => value is Enum member ? EnumName(member.GetType(), member.ToString()) : value;

    private static Dictionary<string, object> ValueSchema(Type type, SortedDictionary<string, Type> definitions)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string))
            return new() { ["type"] = "string" };
        if (type == typeof(bool))
            return new() { ["type"] = "boolean" };
        if (type == typeof(int) || type == typeof(long) || type == typeof(uint) || type == typeof(ulong))
            return new() { ["type"] = "integer" };
        if (type == typeof(double) || type == typeof(decimal))
            return new() { ["type"] = "number" };
        if (type.IsEnum)
            return EnumSchema(type);
        if (DictionaryValue(type) is { } value)
            return new() { ["type"] = "object", ["additionalProperties"] = ValueSchema(value, definitions) };
        if (ListItem(type) is { } item)
            return new() { ["type"] = "array", ["items"] = ValueSchema(item, definitions) };

        var name = DefinitionName(type);
        if (definitions.TryGetValue(name, out var known) && known != type)
            throw new InvalidOperationException($"{known.FullName} and {type.FullName} both define '{name}'.");
        definitions[name] = type;
        return new() { ["$ref"] = "#/$defs/" + name };
    }

    /// <summary>The names <c>docs.json</c> writes for the members of <paramref name="type"/>.</summary>
    private static List<string> EnumNames(Type type)
    {
        return [.. Enum.GetNames(type).Select(name => EnumName(type, name))];
    }

    private static Dictionary<string, object> EnumSchema(Type type)
    {
        var members = Enum.GetNames(type).Select(name => type.GetField(name)!).ToArray();
        if (members.All(member => member.GetCustomAttribute<DescriptionAttribute>() is null))
            return new() { ["enum"] = EnumNames(type) };
        if (members.Any(member => member.GetCustomAttribute<DescriptionAttribute>() is null))
            throw new InvalidOperationException($"Every member of described enum {type.Name} needs a description.");
        return new()
        {
            ["oneOf"] = members.Select(member => new Dictionary<string, object>
            {
                ["const"] = EnumName(type, member.Name),
                ["description"] = member.GetCustomAttribute<DescriptionAttribute>()!.Description,
            }).ToArray(),
        };
    }

    /// <summary>The name <c>docs.json</c> writes for member <paramref name="name"/>
    /// of <paramref name="type"/>: the name it states, or its camel-cased name
    /// under <see cref="DocEnumConverter{TEnum}"/>, or its member name.</summary>
    private static string EnumName(Type type, string name)
    {
        if (type.GetField(name)!.GetCustomAttribute<JsonStringEnumMemberNameAttribute>() is { } stated)
            return stated.Name;
        var camel = type.GetCustomAttribute<JsonConverterAttribute>()?.ConverterType is { IsGenericType: true } converter
            && converter.GetGenericTypeDefinition() == typeof(DocEnumConverter<>);
        return camel ? JsonNamingPolicy.CamelCase.ConvertName(name) : name;
    }

    private static Type? DictionaryValue(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() is var definition
        && (definition == typeof(IReadOnlyDictionary<,>) || definition == typeof(IDictionary<,>) || definition == typeof(Dictionary<,>))
        && type.GetGenericArguments()[0] == typeof(string)
            ? type.GetGenericArguments()[1]
            : null;

    private static Type? ListItem(Type type)
    {
        if (type.IsArray) return type.GetElementType();
        if (!typeof(IEnumerable).IsAssignableFrom(type) || !type.IsGenericType) return null;
        return type.GetGenericArguments().Single();
    }

    /// <summary><c>DocTransitionGraph</c> is <c>transitionGraph</c>, <c>TrustEntry</c> is <c>trustEntry</c>.</summary>
    private static string DefinitionName(Type type)
    {
        var name = type.Name.StartsWith("Doc", StringComparison.Ordinal) ? type.Name.Substring(3) : type.Name;
        return JsonNamingPolicy.CamelCase.ConvertName(name);
    }
}
