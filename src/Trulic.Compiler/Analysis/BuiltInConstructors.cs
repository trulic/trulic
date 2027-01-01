using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Lowering.ConstructorPolicy;

namespace Trulic.Compiler.Analysis;

public static class BuiltInConstructors
{
    public readonly record struct Constructor(string Name, int Arity, bool IsValue);

    public readonly record struct Owner(
        string Name,
        string Alternative,
        string MemberAlternative,
        IReadOnlyList<Constructor> Constructors);

    public static IReadOnlyList<Owner> All { get; } =
    [
        new(
            "Zone",
            "A zone chosen at run time arrives as a `Zone` parameter.",
            "`.Text` renders one. A zone chosen at run time arrives as a `Zone` parameter. "
                + "To read a civil component, project an `Instant` with `.in(zone)`.",
            MembersOf("Zone")),
        new(
            "CalendarDuration",
            "A span is added to a calendar day with `date.plus(span)`, which rejects the day "
                + "the shifted month does not have, or with `date.plusClamping(span)`, which "
                + "takes it back to the last day the month does have.",
            "`.Text` renders one. A span is added to a calendar day with `date.plus(span)` or "
                + "`date.plusClamping(span)`, and `a.calendarDurationUntil(b)` measures one.",
            MembersOf("CalendarDuration")),
    ];

    private static IReadOnlyList<Constructor> MembersOf(string owner) =>
        [.. ConstructorPolicyFunctions.ConstructorsOf(owner)
            .Select(m => new Constructor(m.Name, (int)m.Arity.Value, m.Call.IsNone))];

    public static IReadOnlyList<string> Owners { get; } =
        All.Select(o => o.Name).ToList();

    private static readonly Dictionary<string, Owner> ByOwner = All.ToDictionary(o => o.Name);

    private static readonly Dictionary<(string Owner, string Member), Constructor> ByName =
        All.SelectMany(o => o.Constructors.Select(c => (o.Name, Item: c)))
            .ToDictionary(pair => (pair.Name, pair.Item.Name), pair => pair.Item);

    public static Owner? Of(string? owner) =>
        owner is not null && ByOwner.TryGetValue(owner, out var item) ? item : null;

    public static Constructor? Named(string? owner, string? member) =>
        owner is not null && member is not null && ByName.TryGetValue((owner, member), out var item) ? item : null;

    public static IReadOnlyCollection<(string Owner, string Member)> CallNames { get; } =
        All.SelectMany(o => o.Constructors.Where(c => !c.IsValue).Select(c => (o.Name, c.Name)))
            .ToList();
}
