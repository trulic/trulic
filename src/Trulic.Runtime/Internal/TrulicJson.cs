using System;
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
