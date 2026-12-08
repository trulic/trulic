using System.Collections.Generic;
using System.Linq;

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
            [
                new("Utc", 0, IsValue: true),
                new("FixedOffset", 2, IsValue: false),
                new("Of", 1, IsValue: false),
            ]),
        new(
            "CalendarDuration",
            "A span is added to a calendar day with `date.plus(span)`, which rejects the day "
                + "the shifted month does not have, or with `date.plusClamping(span)`, which "
                + "takes it back to the last day the month does have.",
            "`.Text` renders one. A span is added to a calendar day with `date.plus(span)` or "
                + "`date.plusClamping(span)`, and `a.calendarDurationUntil(b)` measures one.",
            [
                new("Of", 3, IsValue: false),
                new("Years", 1, IsValue: false),
                new("Months", 1, IsValue: false),
                new("Days", 1, IsValue: false),
            ]),
    ];

    public static IReadOnlyList<string> Owners { get; } =
        All.Select(o => o.Name).ToList();

    public static Owner? Of(string? owner) =>
        owner is null ? null : All.Cast<Owner?>().FirstOrDefault(o => o!.Value.Name == owner);

    public static Constructor? Named(string? owner, string? member) =>
        member is null || Of(owner) is not { } found
            ? null
            : found.Constructors.Cast<Constructor?>().FirstOrDefault(c => c!.Value.Name == member);

    public static IReadOnlyCollection<(string Owner, string Member)> CallNames { get; } =
        All.SelectMany(o => o.Constructors.Where(c => !c.IsValue).Select(c => (o.Name, c.Name)))
            .ToList();
}
