using System.Collections;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Trulic.Compiler.Docs;

[AttributeUsage(AttributeTargets.Property)]
public sealed class DocOptionalAttribute : Attribute;

[AttributeUsage(AttributeTargets.Property)]
public sealed class DocConstAttribute(string value) : Attribute
{
    public string Value { get; } = value;
}

[AttributeUsage(AttributeTargets.Property)]
public sealed class DocSignedAttribute : Attribute;

[AttributeUsage(AttributeTargets.Property)]
public sealed class DocRangeAttribute(int minimum) : Attribute
{
    public int Minimum { get; } = minimum;

    public int Maximum { get; init; } = int.MaxValue;
}

[AttributeUsage(AttributeTargets.Property)]
public sealed class DocNonEmptyAttribute : Attribute;

[AttributeUsage(AttributeTargets.Property)]
public sealed class DocNonEmptyTextAttribute : Attribute;

[AttributeUsage(AttributeTargets.Property)]
public sealed class DocPatternAttribute(string pattern) : Attribute
{
    public string Pattern { get; } = pattern;
}

public sealed class DocEnumConverter<TEnum>() : JsonStringEnumConverter<TEnum>(JsonNamingPolicy.CamelCase)
    where TEnum : struct, Enum;

public static class DocJson
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    public static string NameOf<TEnum>(TEnum value) where TEnum : struct, Enum =>
        JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Converters = { new MemberNames() },
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { OmitEmpty } },
        };
        options.MakeReadOnly();
        return options;
    }

    private static void OmitEmpty(JsonTypeInfo type)
    {
        foreach (var property in type.Properties)
        {
            if (property.AttributeProvider?.IsDefined(typeof(DocOptionalAttribute), inherit: false) == true)
                property.ShouldSerialize = static (_, value) => !IsEmpty(value);
        }
    }

    private sealed class MemberNames : JsonConverterFactory
    {
        private static readonly JsonStringEnumConverter Names = new();

        public override bool CanConvert(Type typeToConvert) =>
            typeToConvert.IsEnum && !typeToConvert.IsDefined(typeof(JsonConverterAttribute), inherit: false);

        public override JsonConverter? CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
            Names.CreateConverter(typeToConvert, options);
    }

    internal static bool IsEmpty(object? value) => value switch
    {
        null => true,
        bool flag => !flag,
        ICollection collection => collection.Count == 0,
        _ => false,
    };
}
