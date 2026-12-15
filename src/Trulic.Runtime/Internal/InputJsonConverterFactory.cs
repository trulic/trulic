using System;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Trulic.Runtime.Internal;

/// <summary>
/// JSON converter factory for <see cref="Input{T}"/>. Always captures raw JSON for partial
/// inspection and routes <see cref="Input{T}.Parse"/> through creation rules regardless of
/// serializer options (#1761, #1766).
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class InputJsonConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) =>
        typeToConvert.IsGenericType && typeToConvert.GetGenericTypeDefinition() == typeof(Input<>);

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        var inner = typeToConvert.GetGenericArguments()[0];
        var converterType = typeof(InputJsonConverter<>).MakeGenericType(inner);
        return (JsonConverter)Activator.CreateInstance(converterType)!;
    }

    private sealed class InputJsonConverter<T> : JsonConverter<Input<T>>
    {
        public override bool HandleNull => true;

        public override Input<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            return Input.From<T>(document.RootElement.Clone());
        }

        public override void Write(Utf8JsonWriter writer, Input<T> value, JsonSerializerOptions options)
        {
            if (value is null || value.Raw is null)
            {
                writer.WriteNullValue();
                return;
            }
            if (value.Raw is JsonElement element)
            {
                element.WriteTo(writer);
                return;
            }
            JsonSerializer.Serialize(writer, value.Raw, options);
        }
    }
}
