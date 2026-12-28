using Store.Orders;

namespace Trulic.HostTesting.Tests;

/// <summary>A host that saves whole orders and runs the rule, with one place for a defect in each part.</summary>
internal sealed class OrderHost : IHostUnderTest<Order, Order.Command>
{
    private readonly List<object> _events = [];
    private Order? _saved;

    /// <summary>What the host saves, from the order before the command and the order that the rule gives.</summary>
    public Func<Order, Order.Command, Order, Order> Save { get; init; } = (_, _, next) => next;

    public Func<Order.Command, IEnumerable<object>, IEnumerable<object>> Publish { get; init; } = (_, events) => events;

    public Func<Order.Command, HostAnswer, HostAnswer> Answer { get; init; } = (_, answer) => answer;

    public Func<Order, HostState<Order>>? Expose { get; init; }

    public Func<IReadOnlyList<object>, IEnumerable<object>> Show { get; init; } = events => events;

    public Action<Order> Reset { get; init; } = _ => { };

    public Task ResetAsync(Order start)
    {
        Reset(start);
        (_saved, _) = (start, 0);
        _events.Clear();
        return Task.CompletedTask;
    }

    public Task<HostAnswer> RunStepAsync(Order.Command step)
    {
        var before = _saved!;
        var result = OrderTransitions.Apply(before, step);
        _saved = Save(before, step, result.IsOk ? result.Value.Result : before);
        _events.AddRange(Publish(step, result.IsOk ? result.Value.Events : []));
        return Task.FromResult(Answer(step, result.IsOk ? HostAnswer.Accepted : HostAnswer.Rejected(result.Error)));
    }

    public Task<HostObservation<Order>> ObserveAsync() => Task.FromResult(Expose is null
        ? new HostObservation<Order>(_saved, Show(_events))
        : new HostObservation<Order>(Expose(_saved!), Show(_events)));
}
