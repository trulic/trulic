using System.Collections;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Trulic.Compiler.Docs;

/// <summary>
/// Marks a <see cref="DocSystem"/> property that <c>docs.json</c> leaves out
/// when it holds nothing: null, <c>false</c>, or an empty list or map. The
/// generated schema lists every other property as required.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class DocOptionalAttribute : Attribute;

/// <summary>Pins a string property of the model to one value in the
/// generated schema, such as the artifact version.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class DocConstAttribute(string value) : Attribute
{
    /// <summary>The one value the property holds.</summary>
    public string Value { get; } = value;
}

/// <summary>Writes an enum of the model as its camel-cased member name
/// (<c>externReached</c>, <c>verified</c>).</summary>
public sealed class DocEnumConverter<TEnum>() : JsonStringEnumConverter<TEnum>(JsonNamingPolicy.CamelCase)
    where TEnum : struct, Enum;

/// <summary>How <c>docs.json</c> serializes the <see cref="DocSystem"/>.</summary>
public static class DocJson
{
    /// <summary>The serializer options of <c>docs.json</c>: camel-cased
    /// names, indented, and each <see cref="DocOptionalAttribute"/> property
    /// left out when it holds nothing.</summary>
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    /// <summary>The name <c>docs.json</c> writes for <paramref name="value"/>: its camel-cased member name.</summary>
    public static string NameOf<TEnum>(TEnum value) where TEnum : struct, Enum =>
        JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    /// <summary>The model as <c>docs.json</c> holds it.</summary>
    public static string Serialize(DocSystem docs) => JsonSerializer.Serialize(docs, Options);

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            // An enum of the model names its converter; the evidence records'
            // enums, which name none, write their member names.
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

    /// <summary>Writes an enum that names no converter of its own by its
    /// member name. A converter of the options outranks one a type names, so
    /// this one leaves such a type alone.</summary>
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
