using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Trulic.Runtime;

public static partial class TrulicJson
{
    private static JsonConverter[] CreateTimeConverters()
    {
        var converters = new List<JsonConverter>(ExactConverters)
        {
            Text<DateTimeOffset>(static (object? raw, out DateTimeOffset value) => TryInstant(raw, out value, out _),
                FormatInstant, "not an Instant"),
            Text<DateTime>(TryLocalDateTime, value => TrulicText.Of(value), "not a date-time without a zone"),
            Text<TimeSpan>(static (object? raw, out TimeSpan value) => TrulicDuration.TryParse(raw as string, out value),
                value => TrulicText.Of(value), "not a Duration"),
        };
        foreach (var type in new[] { DateOnlyType, TimeOnlyType })
            if (type is not null)
                converters.Add((JsonConverter)Activator.CreateInstance(typeof(CivilConverter<>).MakeGenericType(type), nonPublic: true)!);
        return converters.ToArray();
    }

    /// <summary>Write an instant in the boundary's UTC text form.</summary>
    public static string FormatInstant(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);

    private static ScalarConverter<T> Text<T>(ReadScalar<T> read, Func<T, string> format, string refusal)
        where T : struct =>
        new(read, (writer, value) => writer.WriteStringValue(format(value)), refusal, format);

    private delegate bool ReadScalar<T>(object? raw, out T value);

    private class ScalarConverter<T>(ReadScalar<T> read, Action<Utf8JsonWriter, T> write,
        string refusal, Func<T, string> format) : JsonConverter<T> where T : struct
    {
        private T Parse(object? raw) =>
            read(raw, out var value) ? value : throw new JsonException(refusal);

        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            var value = document.RootElement;
            return Parse(value.ValueKind == JsonValueKind.String ? value.GetString() : value);
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            write(writer, value);

        public override T ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            Parse(reader.GetString());

        public override void WriteAsPropertyName(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WritePropertyName(format(value));
    }

    private sealed class CivilConverter<T>() : ScalarConverter<T>(ReadCivilTime,
        static (writer, value) => writer.WriteStringValue(TrulicText.Of(value)),
        typeof(T) == DateOnlyType ? "not a Date" : "not a Time", static value => TrulicText.Of(value))
        where T : struct
    {
        private static bool ReadCivilTime(object? raw, out T value) =>
            TryCivilTime(raw as string, out value);
    }

    private sealed class ExactBigInteger() : ScalarConverter<BigInteger>(ReadInteger,
        static (writer, value) => writer.WriteRawValue(value.ToString(CultureInfo.InvariantCulture)), "not an exact integer",
        static value => value.ToString(CultureInfo.InvariantCulture))
    {
        private static bool ReadInteger(object? raw, out BigInteger value) =>
            BigInteger.TryParse(raw is JsonElement { ValueKind: JsonValueKind.Number } number ? number.GetRawText() : raw as string,
                NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private sealed class UnsupportedNumberFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type type)
        {
            if (type == typeof(double) || type == typeof(float)
                || type.FullName is "System.Half" or "System.Runtime.InteropServices.NFloat" or "System.Numerics.Complex")
                return true;
            var numeric = Array.Exists(type.GetInterfaces(), static contract =>
                contract.IsGenericType && contract.GetGenericTypeDefinition().FullName == "System.Numerics.INumberBase`1");
            if (!numeric || type == typeof(decimal) || type == typeof(BigInteger))
                return false;
            if (type.Assembly != typeof(decimal).Assembly)
                return true;
            if (type.FullName is "System.Int128" or "System.UInt128")
                return false;
            return Type.GetTypeCode(type) is not (TypeCode.SByte or TypeCode.Byte or TypeCode.Int16 or TypeCode.UInt16
                or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Char);
        }

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
            (JsonConverter)Activator.CreateInstance(typeof(NoApproximation<>).MakeGenericType(typeToConvert), nonPublic: true)!;
    }

    private sealed class NoApproximation<T> : JsonConverter<T>
    {
        private const string Refusal = "numeric host type has no exact JSON codec";

        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new JsonException(Refusal);
        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            throw new JsonException(Refusal);
        public override T ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new JsonException(Refusal);
        public override void WriteAsPropertyName(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            throw new JsonException(Refusal);
    }
}
