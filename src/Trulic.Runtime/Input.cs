using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Runtime.Internal;

namespace Trulic.Runtime;

/// <summary>
/// External boundary input for <typeparamref name="T"/> (#1761). Replaces <c>Draft&lt;T&gt;</c>
/// as the single representation for partial forms and full domain creation.
/// <para>
/// Inspect <see cref="Errors"/> (or <see cref="ToErrorMap"/>) to see failures on supplied fields
/// without producing a <typeparamref name="T"/>. Call <see cref="Parse"/> (or <c>T.Parse(input)</c>)
/// to run full domain creation and receive a <see cref="ParseResult{T}"/>.
/// </para>
/// </summary>
[JsonConverter(typeof(InputJsonConverterFactory))]
public sealed class Input<T>
{
    private readonly Func<ParseResult<T>> _parse;
    private readonly IReadOnlyList<ParseError> _errors;

    internal Input(object? raw, IReadOnlyList<ParseError> errors, Func<ParseResult<T>> parse)
    {
        Raw = raw;
        _errors = errors;
        _parse = parse;
    }

    /// <summary>The retained external input (for JSON, a cloned <see cref="JsonElement"/>).</summary>
    public object? Raw { get; }

    /// <summary>
    /// Validation errors for supplied fields only (omitted required fields and cross-field checks
    /// are deferred until <see cref="Parse"/>). Never null.
    /// </summary>
    public IReadOnlyList<ParseError> Errors => _errors;

    /// <summary>True when no supplied field has a validation error.</summary>
    public bool IsValid => _errors.Count == 0;

    /// <summary>Projects supplied-field <see cref="Errors"/> into a deterministic path-keyed map.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> ToErrorMap(Func<ParseError, string>? select = null)
    {
        select ??= static e => e.Message ?? e.Code;
        var groups = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var error in _errors)
        {
            if (!groups.TryGetValue(error.Path, out var list))
            {
                groups[error.Path] = list = new List<string>();
                order.Add(error.Path);
            }
            list.Add(select(error));
        }
        var result = new Dictionary<string, IReadOnlyList<string>>(order.Count, StringComparer.Ordinal);
        foreach (var key in order)
            result[key] = groups[key].AsReadOnly();
        return result;
    }

    /// <summary>Runs the full creation boundary parser and returns the domain value or accumulated errors.</summary>
    public ParseResult<T> Parse() => _parse();
}

/// <summary>Factory and retention helpers for <see cref="Input{T}"/> (#1761).</summary>
public static class Input
{
    [ThreadStatic] private static InputReads? _current;

    private static readonly ConcurrentDictionary<Type, Func<object?, object>> Factories = new();

    /// <summary>Creates an <see cref="Input{T}"/> for a generated Trulic domain type <typeparamref name="T"/>.</summary>
    public static Input<T> From<T>(object? raw)
    {
        var factory = Factories.GetOrAdd(typeof(T), static type => BuildFactory(type));
        return (Input<T>)factory(raw);
    }

    /// <summary>Creates an <see cref="Input{T}"/> from raw data and its generated boundary parser delegate.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Input<T> Create<T>(object? raw, Func<object?, string, bool, ParseResult<T>> parse)
    {
        if (parse is null) throw new ArgumentNullException(nameof(parse));

        var retainedRaw = raw is JsonElement je && je.ValueKind != JsonValueKind.Undefined
            ? (object)je.Clone()
            : raw;
        var reads = new InputReads();
        var partial = Run(reads, retainedRaw, parse, draft: true);
        var errors = partial.IsSuccess ? Array.Empty<ParseError>() : partial.Errors;
        return new Input<T>(retainedRaw, errors, () => Run(reads.Replay(), retainedRaw, parse, draft: false));
    }

    /// <summary>Reads generated sequence input that may only be read once.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static T Read<T>(object input, Func<object, T> read) =>
        _current is { } reads ? reads.Read(input, read) : read(input);

    /// <summary>Retains a generated parser input value across boxing and full parsing.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static T Retain<T>(T input, Func<T, T> retain) where T : struct =>
        _current is { } reads ? reads.Retain(input, retain) : input;

    /// <summary>Reuses the decoded value of a structured map key during full parsing.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static object? ReadKey(string key, Func<string, object?> decode) =>
        _current is { } reads ? reads.ReadKey(key, decode) : decode(key);

    private static Func<object?, object> BuildFactory(Type type)
    {
        var target = type.IsEnum
            ? type.Assembly.GetType(type.FullName + "Boundary", throwOnError: false)
            : type;
        if (target is null)
            throw new NotSupportedException($"Type '{type.FullName}' does not have a generated Trulic boundary parser.");

        var method = target.GetMethod(
            "ParseInput",
            BindingFlags.Public | BindingFlags.Static,
            binder: null,
            types: new[] { typeof(object) },
            modifiers: null);
        if (method is null)
            throw new NotSupportedException($"Type '{type.FullName}' does not expose a single-argument ParseInput(object?) boundary entry.");

        return (Func<object?, object>)Delegate.CreateDelegate(typeof(Func<object?, object>), method);
    }

    private static ParseResult<T> Run<T>(
        InputReads reads,
        object? input,
        Func<object?, string, bool, ParseResult<T>> parse,
        bool draft)
    {
        var previous = _current;
        _current = reads;
        try { return parse(input, string.Empty, draft); }
        finally { _current = previous; }
    }

    private sealed class InputReads(InputReads? recorded = null)
    {
        private readonly ConditionalWeakTable<object, List<object?>> _values = recorded?._values ?? new();
        private readonly ConditionalWeakTable<object, StrongBox<int>>? _positions = recorded is null ? null : new();
        private readonly List<(object Input, object Retained)> _retained = recorded?._retained ?? new();
        private Dictionary<string, object?>? _keys = recorded?._keys;
        private int _nextRetained;

        public InputReads Replay() => new(this);

        public T Read<T>(object input, Func<object, T> read)
        {
            if (_positions is null)
            {
                var value = read(input);
                _values.GetValue(input, static _ => new List<object?>()).Add(value);
                return value;
            }

            if (_values.TryGetValue(input, out var values))
            {
                var position = _positions.GetValue(input, static _ => new StrongBox<int>());
                if (position.Value < values.Count) return (T)values[position.Value++]!;
            }

            return read(input);
        }

        public T Retain<T>(T input, Func<T, T> retain) where T : struct
        {
            if (_positions is null)
            {
                var value = retain(input);
                _retained.Add((input, value));
                return value;
            }

            if (_nextRetained < _retained.Count && Matches(_retained[_nextRetained].Input, input))
                return (T)_retained[_nextRetained++].Retained;

            foreach (var read in _retained)
                if (Matches(read.Input, input)) return (T)read.Retained;

            return input;
        }

        private static bool Matches<T>(object candidate, T input) where T : struct =>
            candidate is T value && EqualityComparer<T>.Default.Equals(value, input);

        public object? ReadKey(string key, Func<string, object?> decode)
        {
            if (_keys is { } keys && keys.TryGetValue(key, out var previous)) return previous;

            var value = decode(key);
            if (_positions is null) (_keys ??= new()).Add(key, value);
            return value;
        }
    }
}
