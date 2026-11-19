using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Trulic.Runtime;

/// <summary>Boundary input that passed draft parsing for <typeparamref name="T"/>.</summary>
public sealed class Draft<T>
{
    private readonly Func<ParseResult<T>> _validate;

    internal Draft(object? input, Func<ParseResult<T>> validate)
    {
        Input = input;
        _validate = validate;
    }

    /// <summary>The original input, including the presence of each supplied field.</summary>
    /// <remarks>Keep the original input unedited between parsing and validation.</remarks>
    public object? Input { get; }

    /// <summary>Runs the full parser and returns the domain value or the accumulated errors.</summary>
    public ParseResult<T> Validate() => _validate();
}

/// <summary>Support for generated draft parsers.</summary>
public static class Draft
{
    [ThreadStatic] private static InputReads? _current;

    /// <summary>Runs draft parsing and retains the input and its parser on success.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static ParseResult<Draft<T>> Parse<T>(object? input, Func<object?, string, bool, ParseResult<T>> parse)
    {
        if (parse is null) throw new ArgumentNullException(nameof(parse));

        var reads = new InputReads();
        var result = Run(reads, input, parse, draft: true);
        return result.IsSuccess
            ? ParseResult.Success(new Draft<T>(input, () => Run(reads.Replay(), input, parse, draft: false)))
            : ParseResult.Failure<Draft<T>>(result.Errors);
    }

    /// <summary>Reads generated sequence input that may only be read once.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static T Read<T>(object input, Func<object, T> read) =>
        _current is { } reads ? reads.Read(input, read) : read(input);

    /// <summary>Retains a generated parser input value across boxing and validation.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static T Retain<T>(T input, Func<T, T> retain) where T : struct =>
        _current is { } reads ? reads.Retain(input, retain) : input;

    /// <summary>Reuses the decoded value of a structured map key during validation.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static object? ReadKey(string key, Func<string, object?> decode) =>
        _current is { } reads ? reads.ReadKey(key, decode) : decode(key);

    private static ParseResult<T> Run<T>(InputReads reads, object? input,
        Func<object?, string, bool, ParseResult<T>> parse, bool draft)
    {
        var previous = _current;
        _current = reads;
        try { return parse(input, string.Empty, draft); }
        finally { _current = previous; }
    }

    private sealed class InputReads
    {
        private readonly ConditionalWeakTable<object, List<object?>> _values;
        private readonly ConditionalWeakTable<object, ReadPosition>? _positions;
        private readonly List<(object Input, object Retained)> _retained;
        private Dictionary<string, object?>? _keys;
        private int _nextRetained;

        public InputReads()
        {
            _values = new();
            _retained = new();
        }

        private InputReads(InputReads recorded)
        {
            _values = recorded._values;
            _retained = recorded._retained;
            _keys = recorded._keys;
            _positions = new();
        }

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
                var position = _positions.GetValue(input, static _ => new ReadPosition());
                if (position.Next < values.Count) return (T)values[position.Next++]!;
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

            // A host callback can read retained values in a different order in full mode.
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
            if (_positions is null) (_keys ??= new(StringComparer.Ordinal)).Add(key, value);
            return value;
        }

        private sealed class ReadPosition
        {
            public int Next { get; set; }
        }
    }
}
