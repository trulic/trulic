using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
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
    private static readonly ConditionalWeakTable<JsonSerializerOptions, ConcurrentDictionary<Type, Lazy<JsonConverter?>>> HostConverterCache = new();
    private static readonly ConditionalWeakTable<JsonSerializerOptions, RestorationToken> RestorationTokens = new();
    [ThreadStatic] private static int _hostJsonReadDepth;
    [ThreadStatic] private static int _nestedBoundaryReadDepth;

    internal static void RegisterRestorationOptions(JsonSerializerOptions options, RestorationToken token) =>
        RestorationTokens.Add(options, token);

    /// <summary>True when <paramref name="options"/> was produced by <see cref="DomainRestorer.CreateJsonOptions"/>.</summary>
    public static bool IsRestoration(JsonSerializerOptions? options) =>
        options is not null && RestorationTokens.TryGetValue(options, out _);

    /// <summary>Returns the <see cref="RestorationToken"/> bound to <paramref name="options"/>, or null for creation.</summary>
    public static RestorationToken? GetRestorationToken(JsonSerializerOptions? options) =>
        options is not null && RestorationTokens.TryGetValue(options, out var found) ? found : null;

    /// <summary>Retrieves the <see cref="RestorationToken"/> bound to <paramref name="options"/>, if any.</summary>
    public static bool TryGetRestorationToken(JsonSerializerOptions? options, out RestorationToken? token)
    {
        if (options is not null && RestorationTokens.TryGetValue(options, out var found))
        {
            token = found;
            return true;
        }
        token = null;
        return false;
    }

    /// <summary>Throws a <see cref="JsonException"/> carrying the exact boundary parse path and code (#1645, #1766).</summary>
    public static Exception ThrowParseFailure(string label, IReadOnlyList<ParseError> errors, bool nestedInHost = false)
    {
        if (errors is null || errors.Count == 0)
            throw new JsonException($"not a {label}");
        var first = errors[0];
        var detail = string.IsNullOrEmpty(first.Path)
            ? $"not a {label}: {first.Code}"
            : $"not a {label} at '{first.Path}': {first.Code}";
        // When nested directly inside an external host DTO/collection (outside our own ReadArgument/ReadDirectRecord),
        // leave Path null so System.Text.Json populates the enclosing host path while Message preserves the field detail.
        var jsonPath = nestedInHost && _nestedBoundaryReadDepth == 0
            ? null
            : ToJsonPath(first.Path);
        var exception = new JsonException(detail, jsonPath, lineNumber: null, bytePositionInLine: null);
        ParseFailureErrors.Add(exception, errors);
        throw exception;
    }

    /// <summary>Remaps leading declared field names in <paramref name="errors"/> through <paramref name="policy"/>.</summary>
    public static IReadOnlyList<ParseError> ApplyNamingPolicy(
        IReadOnlyList<ParseError> errors,
        JsonNamingPolicy? policy,
        string[] declaredWireNames)
    {
        if (policy is null || errors.Count == 0 || declaredWireNames.Length == 0)
            return errors;
        ParseError[]? remapped = null;
        for (var i = 0; i < errors.Count; i++)
        {
            var err = errors[i];
            if (string.IsNullOrEmpty(err.Path))
                continue;
            var sep = err.Path.IndexOfAny(['.', '[']);
            var head = sep < 0 ? err.Path : err.Path.Substring(0, sep);
            string? match = null;
            for (var j = 0; j < declaredWireNames.Length; j++)
            {
                if (string.Equals(declaredWireNames[j], head, StringComparison.Ordinal))
                {
                    match = policy.ConvertName(head);
                    break;
                }
            }
            if (match is null || string.Equals(match, head, StringComparison.Ordinal))
                continue;
            if (remapped is null)
            {
                remapped = new ParseError[errors.Count];
                for (var k = 0; k < errors.Count; k++)
                    remapped[k] = errors[k];
            }
            var newPath = sep < 0 ? match : match + err.Path.Substring(sep);
            remapped[i] = new ParseError(newPath, err.Code, err.Message, err.Meta);
        }
        return remapped ?? errors;
    }

    private static readonly byte[] NullUtf8 = [(byte)'n', (byte)'u', (byte)'l', (byte)'l'];

    /// <summary>True when <typeparamref name="T"/> is <see cref="Option{T}"/> or an alias over it and accepts JSON null.</summary>
    public static bool AllowsNullArgument<T>() => NullArgumentInfo<T>.Allowed;

    private static class NullArgumentInfo<T>
    {
        public static readonly bool Allowed = Compute(typeof(T));

        private static bool Compute(Type type)
        {
            while (true)
            {
                if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Option<>))
                    return true;
                if (!type.IsValueType)
                    return false;
                var valProp = type.GetProperty("Value", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                var parseMethod = type.GetMethod("Parse", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static, null, [typeof(object)], null);
                if (valProp is null || parseMethod is null || valProp.PropertyType == type)
                    return false;
                type = valProp.PropertyType;
            }
        }
    }

    /// <summary>Deserializes a generic type argument from JSON, rebasing nested boundary and list-element paths.</summary>
    public static ParseResult<TArgument> ReadArgument<TArgument>(object? raw, string path, JsonSerializerOptions options, bool civilTime)
    {
        var exact = OptionsFor(options, typeof(TArgument), civilTime);
        try
        {
            using var __civil = BeginOperation(civilTime);
            _nestedBoundaryReadDepth++;
            try
            {
                TArgument? value = raw is JsonElement element
                    ? JsonSerializer.Deserialize<TArgument>(element, exact)
                    : raw is null
                        ? JsonSerializer.Deserialize<TArgument>(NullUtf8, exact)
                        : JsonSerializer.Deserialize<TArgument>(JsonSerializer.SerializeToUtf8Bytes<object?>(raw, exact), exact);
                if (value is not null)
                    return ParseResult.Success(value);
            }
            finally
            {
                _nestedBoundaryReadDepth--;
            }
        }
        catch (JsonException jex) when (TryGetParseErrors(jex, out var nested))
        {
            if (raw is JsonElement arr && arr.ValueKind == JsonValueKind.Array
                && TryGetArrayElementType(typeof(TArgument), out var elemType))
            {
                var indexed = TryRebaseFailingArrayElement(arr, elemType!, path, exact, civilTime);
                if (indexed is not null)
                    return ParseResult.Failure<TArgument>(indexed);
            }
            return ParseResult.Failure<TArgument>(RebaseErrors(path, nested));
        }
        catch (JsonException)
        {
        }
        catch (NotSupportedException)
        {
        }
        return ParseResult.Failure<TArgument>(new ParseError(path, TrulicParseSupport.IsNull(raw) ? "MissingRequired" : "InvalidFormat"));
    }

    private static bool TryGetArrayElementType(Type type, out Type? elementType)
    {
        if (type.IsArray)
        {
            elementType = type.GetElementType();
            return elementType is not null;
        }
        if (type.IsGenericType)
        {
            var def = type.GetGenericTypeDefinition();
            if (def == typeof(List<>) || def == typeof(IList<>) || def == typeof(IReadOnlyList<>)
                || def == typeof(IEnumerable<>) || def == typeof(ICollection<>) || def == typeof(IReadOnlyCollection<>)
                || def == typeof(TrulicList<>) || def == typeof(TrulicSet<>))
            {
                elementType = type.GetGenericArguments()[0];
                return true;
            }
        }
        elementType = null;
        return false;
    }

    private static IReadOnlyList<ParseError>? TryRebaseFailingArrayElement(
        JsonElement array,
        Type elementType,
        string path,
        JsonSerializerOptions exact,
        bool civilTime)
    {
        var index = 0;
        using var __civil = BeginOperation(civilTime);
        _nestedBoundaryReadDepth++;
        try
        {
            foreach (var item in array.EnumerateArray())
            {
                var itemPath = TrulicParseSupport.Index(path, index);
                try
                {
                    _ = JsonSerializer.Deserialize(item, elementType, exact);
                }
                catch (JsonException itemEx) when (TryGetParseErrors(itemEx, out var itemErrors))
                {
                    if (item.ValueKind == JsonValueKind.Array && TryGetArrayElementType(elementType, out var nestedElemType))
                    {
                        var nestedIndexed = TryRebaseFailingArrayElement(item, nestedElemType!, itemPath, exact, civilTime);
                        if (nestedIndexed is not null)
                            return nestedIndexed;
                    }
                    return RebaseErrors(itemPath, itemErrors);
                }
                catch (JsonException)
                {
                    return [new ParseError(itemPath, "InvalidFormat")];
                }
                index++;
            }
        }
        finally
        {
            _nestedBoundaryReadDepth--;
        }
        return null;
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

    /// <summary>Parses a type declared in a referenced assembly through its public boundary entry points.</summary>
    public static bool TryParseExternal<T>(
        object? raw,
        string path,
        bool draft,
        Func<object?, ParseResult<T>> parseFull,
        Func<object?, Input<T>> parseInput,
        out T value,
        out IReadOnlyList<ParseError>? errors)
    {
        if (!draft)
        {
            var result = parseFull(raw);
            if (result.IsSuccess)
            {
                value = result.Value;
                errors = null;
                return true;
            }
            value = default!;
            errors = RebaseErrors(path, result.Errors);
            return false;
        }

        // Draft mode validates supplied fields and keeps the unvalidated draft value opaque.
        var input = parseInput(raw);
        value = default!;
        errors = input.Errors.Count > 0 ? RebaseErrors(path, input.Errors) : null;
        return false;
    }

    /// <summary>Parses a type declared in a referenced assembly as a <see cref="ParseResult{T}"/> delegate target.</summary>
    public static ParseResult<T> ParseExternal<T>(
        object? raw,
        string path,
        bool draft,
        Func<object?, ParseResult<T>> parseFull,
        Func<object?, Input<T>> parseInput)
    {
        // Outside an active Input<T> draft recording run, always execute full validation so callers
        // cannot obtain default(T) or an unchecked value from this public helper.
        if (!draft || !Input.IsInsideDraftParse)
        {
            var result = parseFull(raw);
            return result.IsSuccess
                ? result
                : ParseResult.Failure<T>(RebaseErrors(path, result.Errors));
        }

        var input = parseInput(raw);
        return input.Errors.Count > 0
            ? ParseResult.Failure<T>(RebaseErrors(path, input.Errors))
            : default;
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

    /// <summary>Finds a cached host-registered converter in <see cref="JsonSerializerOptions.Converters"/> for <paramref name="type"/>.</summary>
    public static bool TryGetHostConverter(JsonSerializerOptions options, Type type, out JsonConverter? converter)
    {
        if (options.Converters.Count == 0)
        {
            converter = null;
            return false;
        }
        if (!options.IsReadOnly)
        {
            converter = ResolveHostConverter(options, type);
            return converter is not null;
        }
        var cache = HostConverterCache.GetValue(options, static _ => new ConcurrentDictionary<Type, Lazy<JsonConverter?>>());
        if (!cache.TryGetValue(type, out var lazy))
        {
            lazy = cache.GetOrAdd(
                type,
                new Lazy<JsonConverter?>(() => ResolveHostConverter(options, type), LazyThreadSafetyMode.ExecutionAndPublication));
        }
        converter = lazy.Value;
        return converter is not null;
    }

    private static JsonConverter? ResolveHostConverter(JsonSerializerOptions options, Type type)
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
                return candidate;
        }
        return null;
    }

    /// <summary>Reads a field value through an explicit host converter while enforcing required non-nullness and field path.</summary>
    public static T ReadWithHostConverter<T>(JsonElement element, JsonConverter converter, JsonSerializerOptions options, string propertyName, bool allowNull, bool redact = false)
    {
        var jsonPath = "$." + propertyName;
        if (!allowNull && element.ValueKind == JsonValueKind.Null)
            throw new JsonException($"null is not allowed at '{propertyName}'", jsonPath, lineNumber: null, bytePositionInLine: null);
        T? value;
        try
        {
            var rawUtf8 = JsonMarshal.GetRawUtf8Value(element);
            var reader = new Utf8JsonReader(rawUtf8);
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
            throw redact ? RedactJsonException(ex, propertyName) : WithPropertyPath(ex, propertyName);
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
    public static T ReadDirectRecord<T>(JsonElement element, JsonSerializerOptions options, string propertyName, bool redact = false)
    {
        _nestedBoundaryReadDepth++;
        try
        {
            var value = JsonSerializer.Deserialize<T>(element, options);
            if (value is null)
                throw new JsonException($"null is not allowed at '{propertyName}'", "$." + propertyName, lineNumber: null, bytePositionInLine: null);
            return value;
        }
        catch (JsonException ex)
        {
            throw redact ? RedactJsonException(ex, propertyName) : WithPropertyPath(ex, propertyName);
        }
        finally
        {
            _nestedBoundaryReadDepth--;
        }
    }

    private static JsonException RedactJsonException(JsonException ex, string propertyName)
    {
        if (ParseFailureErrors.TryGetValue(ex, out var errors) && errors.Count > 0)
        {
            var redacted = new ParseError[errors.Count];
            for (var i = 0; i < errors.Count; i++)
                redacted[i] = TrulicParseSupport.Redact(errors[i]);
            var rebased = RebaseErrors(propertyName, redacted);
            return (JsonException)ThrowParseFailure(propertyName, rebased, nestedInHost: false);
        }
        var fieldPath = "$." + propertyName;
        return new JsonException($"Invalid value at '{fieldPath}'", fieldPath, lineNumber: null, bytePositionInLine: null);
    }

    /// <summary>Clears the inner JSON path when a boundary read fails directly inside an external host DTO so System.Text.Json attaches the enclosing host path.</summary>
    public static JsonException PrepareBoundaryException(JsonException ex, bool nestedInHost)
    {
        if (!nestedInHost || _nestedBoundaryReadDepth > 0 || string.IsNullOrEmpty(ex.Path))
            return ex;
        var message = ex.Message.Contains(ex.Path, StringComparison.Ordinal)
            ? ex.Message
            : $"{ex.Message} (at '{ex.Path}')";
        var wrapped = new JsonException(message, path: null, ex.LineNumber, ex.BytePositionInLine, ex);
        if (ParseFailureErrors.TryGetValue(ex, out var errors))
            ParseFailureErrors.Add(wrapped, errors);
        return wrapped;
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
        if (definition != typeof(Option<>) && definition != typeof(TrulicList<>) && definition != typeof(TrulicSet<>)
            && definition != typeof(TrulicMap<,>)
            && definition != typeof(KeyValuePair<,>))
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
            if (RestorationTokens.TryGetValue(source, out var restorationToken))
                RestorationTokens.Add(derived, restorationToken);
            return derived;
        }
    }
}
