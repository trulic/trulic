using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>JSON support shared by generated boundary converters.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static partial class TrulicJson
{
    private static readonly Type? DateOnlyType = typeof(System.DateTime).Assembly.GetType("System.DateOnly");
    private static readonly Type? TimeOnlyType = typeof(System.DateTime).Assembly.GetType("System.TimeOnly");
    private static readonly JsonConverter[] ExactConverters =
    [
        new UnsupportedNumberFactory(), new ExactBigInteger(),
        Text<Rational>(TryRational, static value => value.ToString(), "not an exact Rational"),
        new ScalarConverter<decimal>(TryDecimal, static (writer, value) => writer.WriteNumberValue(value),
            "not an exact Decimal", static value => value.ToString(CultureInfo.InvariantCulture)),
    ];
    private static readonly JsonConverter[] TimeConverters = CreateTimeConverters();
    private static readonly ConditionalWeakTable<JsonSerializerOptions, Profiles> Options = new();
    private static readonly AsyncLocal<CivilTimeRule?> CurrentCivilTime = new();
    private static bool UseHostCivilTime => CurrentCivilTime.Value?.UseHostCivilTime == true;

    private static readonly ConditionalWeakTable<JsonException, IReadOnlyList<ParseError>> ParseFailureErrors = new();
    [ThreadStatic] private static int _hostJsonReadDepth;

    /// <summary>Throws a <see cref="JsonException"/> carrying the exact boundary parse path and code (#1645, #1766).</summary>
    public static Exception ThrowParseFailure(string label, IReadOnlyList<ParseError> errors)
    {
        if (errors is null || errors.Count == 0)
            throw new JsonException($"not a {label}");
        var first = errors[0];
        var jsonPath = ToJsonPath(first.Path);
        var detail = string.IsNullOrEmpty(first.Path)
            ? $"not a {label}: {first.Code}"
            : $"not a {label} at '{first.Path}': {first.Code}";
        var exception = new JsonException(detail, jsonPath, lineNumber: null, bytePositionInLine: null);
        ParseFailureErrors.Add(exception, errors);
        throw exception;
    }

    /// <summary>Extracts structured boundary parse errors from a <see cref="JsonException"/> thrown by a generated converter.</summary>
    public static bool TryGetParseErrors(JsonException exception, out IReadOnlyList<ParseError> errors)
    {
        if (exception is not null && ParseFailureErrors.TryGetValue(exception, out var stored))
        {
            errors = stored;
            return true;
        }
        errors = Array.Empty<ParseError>();
        return false;
    }

    /// <summary>Rebases nested boundary parse errors under <paramref name="prefixPath"/>.</summary>
    public static IReadOnlyList<ParseError> RebaseErrors(string prefixPath, IReadOnlyList<ParseError> errors)
    {
        if (string.IsNullOrEmpty(prefixPath))
            return errors;
        var rebased = new ParseError[errors.Count];
        for (var i = 0; i < errors.Count; i++)
        {
            var e = errors[i];
            var path = string.IsNullOrEmpty(e.Path)
                ? prefixPath
                : (e.Path[0] == '[' ? prefixPath + e.Path : prefixPath + "." + e.Path);
            rebased[i] = new ParseError(path, e.Code, e.Message, e.Meta);
        }
        return rebased;
    }

    /// <summary>Begins a scoped host-options record read so generated parsers accept host-converted field values.</summary>
    public static HostJsonReadScope BeginHostJsonRead() => new(enter: true);

    /// <summary>Restores the enclosing host-options read depth.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public readonly struct HostJsonReadScope : IDisposable
    {
        private readonly bool _entered;
        internal HostJsonReadScope(bool enter)
        {
            _entered = enter;
            if (enter) _hostJsonReadDepth++;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_entered) _hostJsonReadDepth--;
        }
    }

    /// <summary>Carries a field value read by an explicit host converter or nested record converter during JSON read.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed class HostValue<T>
    {
        internal HostValue(T value) => Value = value;
        internal T Value { get; }
    }

    /// <summary>Wraps a host-converted field value during a <see cref="BeginHostJsonRead"/> scope.</summary>
    public static object WrapHostValue<T>(T value) => new HostValue<T>(value);

    /// <summary>Unwraps a <see cref="HostValue{T}"/> only while inside a <see cref="BeginHostJsonRead"/> scope.</summary>
    public static bool TryUnwrapHostValue<T>(object? raw, out T value)
    {
        if (_hostJsonReadDepth > 0 && raw is HostValue<T> wrapped)
        {
            value = wrapped.Value;
            return true;
        }
        value = default!;
        return false;
    }

    /// <summary>Finds a host-registered converter in <see cref="JsonSerializerOptions.Converters"/> for <paramref name="type"/>.</summary>
    public static bool TryGetHostConverter(JsonSerializerOptions options, Type type, out JsonConverter? converter)
    {
        var converters = options.Converters;
        for (var i = 0; i < converters.Count; i++)
        {
            var candidate = converters[i];
            if (candidate is null || !candidate.CanConvert(type))
                continue;
            if (candidate is JsonConverterFactory factory)
                candidate = factory.CreateConverter(type, options);
            if (candidate is not null)
            {
                converter = candidate;
                return true;
            }
        }
        converter = null;
        return false;
    }

    /// <summary>Reads a field value through an explicit host converter while enforcing required non-nullness and field path.</summary>
    public static T ReadWithHostConverter<T>(JsonElement element, JsonConverter converter, JsonSerializerOptions options, string propertyName, bool allowNull)
    {
        var jsonPath = "$." + propertyName;
        if (!allowNull && element.ValueKind == JsonValueKind.Null)
            throw new JsonException($"null is not allowed at '{propertyName}'", jsonPath, lineNumber: null, bytePositionInLine: null);
        T? value;
        try
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(element.GetRawText());
            var reader = new Utf8JsonReader(bytes);
            if (!reader.Read())
                throw new JsonException($"empty value at '{propertyName}'", jsonPath, lineNumber: null, bytePositionInLine: null);
            if (converter is JsonConverter<T> typed)
                value = typed.Read(ref reader, typeof(T), options);
            else if (converter is JsonConverter<object> objConverter)
                value = (T?)objConverter.Read(ref reader, typeof(T), options);
            else
                value = InvokeConverterRead<T>(converter, ref reader, options);
        }
        catch (JsonException ex)
        {
            throw WithPropertyPath(ex, propertyName);
        }
        if (!allowNull && value is null)
            throw new JsonException($"null is not allowed at '{propertyName}'", jsonPath, lineNumber: null, bytePositionInLine: null);
        return value!;
    }

    /// <summary>Writes a field value through an explicit host converter while enforcing non-nullness and field path.</summary>
    public static void WriteWithHostConverter<T>(Utf8JsonWriter writer, T value, JsonConverter converter, JsonSerializerOptions options, string propertyName)
    {
        var jsonPath = "$." + propertyName;
        if (value is null)
            throw new JsonException($"null is not allowed at '{propertyName}'", jsonPath, lineNumber: null, bytePositionInLine: null);
        try
        {
            if (converter is JsonConverter<T> typed)
                typed.Write(writer, value, options);
            else if (converter is JsonConverter<object> objConverter)
                objConverter.Write(writer, value, options);
            else
                InvokeConverterWrite(converter, writer, value, options);
        }
        catch (JsonException ex)
        {
            throw WithPropertyPath(ex, propertyName);
        }
    }

    /// <summary>Reads a nested Trulic record under host options and rebases any <see cref="JsonException"/> path.</summary>
    public static T ReadDirectRecord<T>(JsonElement element, JsonSerializerOptions options, string propertyName)
    {
        try
        {
            var value = JsonSerializer.Deserialize<T>(element, options);
            if (value is null)
                throw new JsonException($"null is not allowed at '{propertyName}'", "$." + propertyName, lineNumber: null, bytePositionInLine: null);
            return value;
        }
        catch (JsonException ex)
        {
            throw WithPropertyPath(ex, propertyName);
        }
    }

    /// <summary>Writes a nested Trulic record under host options and rebases any <see cref="JsonException"/> path.</summary>
    public static void WriteDirectRecord<T>(Utf8JsonWriter writer, T value, JsonSerializerOptions options, string propertyName)
    {
        if (value is null)
            throw new JsonException($"null is not allowed at '{propertyName}'", "$." + propertyName, lineNumber: null, bytePositionInLine: null);
        try
        {
            JsonSerializer.Serialize(writer, value, options);
        }
        catch (JsonException ex)
        {
            throw WithPropertyPath(ex, propertyName);
        }
    }

    private static string ToJsonPath(string parsePath) =>
        string.IsNullOrEmpty(parsePath)
            ? "$"
            : (parsePath[0] == '[' ? "$" + parsePath : "$." + parsePath);

    private static JsonException WithPropertyPath(JsonException ex, string propertyName)
    {
        var combined = CombineJsonPath("$." + propertyName, ex.Path);
        if (string.Equals(combined, ex.Path, StringComparison.Ordinal))
            return ex;
        var wrapped = new JsonException(ex.Message, combined, ex.LineNumber, ex.BytePositionInLine, ex);
        if (ParseFailureErrors.TryGetValue(ex, out var errors))
            ParseFailureErrors.Add(wrapped, RebaseErrors(propertyName, errors));
        return wrapped;
    }

    private static string CombineJsonPath(string prefix, string? inner)
    {
        if (string.IsNullOrEmpty(inner) || inner == "$")
            return prefix;
        var rest = inner!.StartsWith("$.", StringComparison.Ordinal)
            ? inner.Substring(2)
            : (inner.StartsWith("$", StringComparison.Ordinal) ? inner.Substring(1) : inner);
        if (string.IsNullOrEmpty(rest))
            return prefix;
        return rest[0] == '[' ? prefix + rest : prefix + "." + rest;
    }

    private static T? InvokeConverterRead<T>(JsonConverter converter, ref Utf8JsonReader reader, JsonSerializerOptions options)
    {
        var cursor = converter.GetType();
        while (cursor is not null && (!cursor.IsGenericType || cursor.GetGenericTypeDefinition() != typeof(JsonConverter<>)))
            cursor = cursor.BaseType;
        if (cursor is null)
            throw new JsonException($"Unsupported converter type '{converter.GetType().FullName}'.");
        var baseType = cursor.GetGenericArguments()[0];
        var bridge = (IHostBridge<T>)Activator.CreateInstance(typeof(HostBridge<,>).MakeGenericType(typeof(T), baseType), converter)!;
        return bridge.Read(ref reader, options);
    }

    private static void InvokeConverterWrite<T>(JsonConverter converter, Utf8JsonWriter writer, T value, JsonSerializerOptions options)
    {
        var cursor = converter.GetType();
        while (cursor is not null && (!cursor.IsGenericType || cursor.GetGenericTypeDefinition() != typeof(JsonConverter<>)))
            cursor = cursor.BaseType;
        if (cursor is null)
            throw new JsonException($"Unsupported converter type '{converter.GetType().FullName}'.");
        var baseType = cursor.GetGenericArguments()[0];
        var bridge = (IHostBridge<T>)Activator.CreateInstance(typeof(HostBridge<,>).MakeGenericType(typeof(T), baseType), converter)!;
        bridge.Write(writer, value, options);
    }

    private interface IHostBridge<T>
    {
        T? Read(ref Utf8JsonReader reader, JsonSerializerOptions options);
        void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options);
    }

    private sealed class HostBridge<T, TBase>(JsonConverter<TBase> inner) : IHostBridge<T>
    {
        public T? Read(ref Utf8JsonReader reader, JsonSerializerOptions options) =>
            (T?)(object?)inner.Read(ref reader, typeof(T), options);
        public void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            inner.Write(writer, (TBase)(object)value!, options);
    }

    /// <summary>Apply a generated module's civil-time rule for a synchronous JSON operation.</summary>
    public static CivilTimeOperation BeginOperation(bool civilTime) => new(civilTime);

    /// <summary>Restores the enclosing civil-time rule when a JSON operation ends.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public readonly struct CivilTimeOperation : IDisposable
    {
        private readonly CivilTimeRule? _current;
        private readonly CivilTimeRule? _previous;

        internal CivilTimeOperation(bool civilTime)
        {
            _previous = CurrentCivilTime.Value;
            _current = new CivilTimeRule(civilTime);
            CurrentCivilTime.Value = _current;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_current is null)
                return;
            _current.Expire();
            CurrentCivilTime.Value = _previous;
        }
    }

    private sealed class CivilTimeRule(bool civilTime)
    {
        // A captured execution context observes expiration through the same rule.
        private volatile bool _active = true;
        public bool UseHostCivilTime => _active && !civilTime;
        public void Expire() => _active = false;
    }

    /// <summary>Get the shared options for exact numeric JSON.</summary>
    public static JsonSerializerOptions ExactOptions(JsonSerializerOptions options) =>
        Options.GetValue(options, static source => new Profiles(source)).Exact.Value;

    /// <summary>Get shared exact options and use the boundary text rule for time arguments.</summary>
    public static JsonSerializerOptions OptionsFor(JsonSerializerOptions options, Type type, bool civilTime) =>
        IsTimeValue(type, civilTime)
            ? Options.GetValue(options, static source => new Profiles(source)).Time.Value
            : ExactOptions(options);

    /// <summary>Get boundary options for a time argument or retain the host's options for another argument.</summary>
    public static JsonSerializerOptions ArgumentOptions(JsonSerializerOptions options, Type type, bool civilTime) =>
        IsTimeValue(type, civilTime: true) ? OptionsFor(options, type, civilTime) : options;

    private static bool IsTimeValue(Type type, bool civilTime)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(DateTimeOffset) || type == typeof(System.DateTime) || type == typeof(TimeSpan))
            return true;
        if (civilTime && IsCivilTime(type))
            return true;
        if (!type.IsGenericType)
            return false;
        var definition = type.GetGenericTypeDefinition();
        if (definition != typeof(Option<>) && definition != typeof(TrulicList<>) && definition != typeof(TrulicMap<,>))
            return false;
        var holdsTime = false;
        foreach (var argument in type.GetGenericArguments())
        {
            if (IsTimeValue(argument, civilTime))
                holdsTime = true;
            else if (!IsPlainScalar(argument) && !IsCivilTime(Nullable.GetUnderlyingType(argument) ?? argument))
                return false;
        }
        return holdsTime;
    }

    private static bool IsCivilTime(Type type) => type == DateOnlyType || type == TimeOnlyType;

    private static bool IsPlainScalar(Type type) =>
        (type.IsPrimitive && type != typeof(double) && type != typeof(float))
        || type == typeof(string) || type == typeof(decimal) || type == typeof(Guid)
        || type == typeof(System.Numerics.BigInteger) || type == typeof(Rational) || type == typeof(TrulicBytes);

    private sealed class Profiles
    {
        public Lazy<JsonSerializerOptions> Exact { get; }
        public Lazy<JsonSerializerOptions> Time { get; }

        public Profiles(JsonSerializerOptions source)
        {
            Exact = new(() => Derive(source, ExactConverters));
            Time = new(() => Derive(source, TimeConverters));
        }

        private JsonSerializerOptions Derive(JsonSerializerOptions source, JsonConverter[] converters)
        {
            var derived = new JsonSerializerOptions(source);
            for (var index = derived.Converters.Count - 1; index >= 0; index--)
                if (Array.IndexOf(TimeConverters, derived.Converters[index]) >= 0)
                    derived.Converters.RemoveAt(index);
            for (var index = converters.Length - 1; index >= 0; index--)
                derived.Converters.Insert(0, converters[index]);
            derived.MakeReadOnly(populateMissingResolver: true);
            // Nested converters can start with either derived copy.
            Options.Add(derived, this);
            return derived;
        }
    }
}
