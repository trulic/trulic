using System.Collections.Immutable;
using System.Linq.Expressions;

namespace Trulic.HostTesting;

/// <summary>
/// The state of a host that does not expose a whole <typeparamref name="TState"/>. Name each field once:
/// <code>new HostState&lt;Order&gt;()
///     .Field(order => order.Total, total)
///     .Case(order => order.Status, "Paid")
///     .NotExposed(order => order.DueAt)</code>
/// The check gives no verdict while a field has no line.
/// </summary>
public sealed class HostState<TState>
    where TState : notnull
{
    private readonly ImmutableList<FieldReading> _readings;

    /// <summary>A state with no field.</summary>
    public HostState()
        : this([])
    {
    }

    private HostState(ImmutableList<FieldReading> readings) => _readings = readings;

    internal IReadOnlyList<FieldReading> Readings => _readings;

    internal static HostState<TState> Whole(TState? state) => new([new FieldReading([], Exposure.Value, state)]);

    /// <summary>The host holds <paramref name="value"/> in <paramref name="field"/>.</summary>
    public HostState<TState> Field<T>(Expression<Func<TState, T>> field, T value) =>
        With(field, Exposure.Value, value);

    /// <summary>The host tells only which case <paramref name="field"/> holds, for example a status column. The report says
    /// that the fields of the case were not compared.</summary>
    public HostState<TState> Case<T>(Expression<Func<TState, T>> field, string caseName)
    {
        ArgumentNullException.ThrowIfNull(caseName);
        return Values.HasCases(typeof(T))
            ? With(field, Exposure.Case, caseName)
            : throw new ArgumentException($"{typeof(T).Name} is not a union or an enum. Use Field.", nameof(field));
    }

    /// <summary>The host does not expose <paramref name="field"/>, and the author accepts that no step compares it.</summary>
    public HostState<TState> NotExposed<T>(Expression<Func<TState, T>> field) =>
        With(field, Exposure.None, null);

    private HostState<TState> With<T>(Expression<Func<TState, T>> field, Exposure exposure, object? value)
    {
        ArgumentNullException.ThrowIfNull(field);
        var path = PathOf(field);
        if (_readings.Find(other => other.Path.Zip(path).All(pair => pair.First == pair.Second)) is { } named)
            throw new ArgumentException(
                $"'{Label(path)}' is in '{Label(named.Path)}', which this state already names, or holds it. Name each part once.",
                nameof(field));
        return new HostState<TState>(_readings.Add(new FieldReading(path, exposure, value)));
    }

    private static string Label(ImmutableArray<string> path) => FieldReading.Label(path, typeof(TState));

    private static ImmutableArray<string> PathOf<T>(Expression<Func<TState, T>> field)
    {
        var path = ImmutableArray.CreateBuilder<string>();
        var at = field.Body;
        while (at is MemberExpression { Expression: { } owner } member)
        {
            if (!Values.FieldsOf(owner.Type).Contains(member.Member.Name))
                break;
            path.Insert(0, member.Member.Name);
            at = owner;
        }
        return at == field.Parameters[0]
            ? path.ToImmutable()
            : throw new ArgumentException($"'{field}' does not name a field. Write one such as 'state => state.Status'.", nameof(field));
    }
}

internal enum Exposure
{
    Value,
    Case,
    None,
}

/// <param name="Path">The names of the fields from the state to the part, empty for the whole state.</param>
/// <param name="Value">The value, or the name of the case.</param>
internal sealed record FieldReading(ImmutableArray<string> Path, Exposure Exposure, object? Value)
{
    public static string Label(ImmutableArray<string> path, Type state) =>
        path.IsEmpty ? Values.NameOf(state) : string.Join('.', path);
}
