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

    /// <summary>Reads generated parser input that may need to survive draft parsing.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static T Read<T>(object input, Func<object, T> read, Func<T, T>? retain = null) =>
        _current is { } reads ? reads.Read(input, read, retain) : read(input);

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

        public InputReads() => _values = new();

        private InputReads(ConditionalWeakTable<object, List<object?>> values)
        {
            _values = values;
            _positions = new();
        }

        public InputReads Replay() => new(_values);

        public T Read<T>(object input, Func<object, T> read, Func<T, T>? retain)
        {
            if (_positions is null)
            {
                var value = read(input);
                if (retain is not null) value = retain(value);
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

        private sealed class ReadPosition
        {
            public int Next { get; set; }
        }
    }
}
