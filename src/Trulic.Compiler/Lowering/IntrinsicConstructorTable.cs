using System.Collections.ObjectModel;

namespace Trulic.Compiler.Lowering;

/// <summary>The built-in constructors and values a qualified name like <c>Bytes.FromHex</c> or
/// <c>Uuid.Empty</c> denotes: each one's arity, type, and lowering kind.</summary>
internal enum IntrinsicConstructorKind
{
    ListRepeat,
    BytesFromHex,
    BytesFromString,
    ZoneFixedOffset,
    ZoneOf,
    CalendarDurationOf,
    CalendarDurationYears,
    CalendarDurationMonths,
    CalendarDurationDays,
}

internal static class IntrinsicConstructorTable
{
    internal sealed record Signature(IntrinsicConstructorKind Kind, int? Arity, string? Denotes);

    private static readonly Dictionary<(string Head, string Member), Signature> Constructors = new()
    {
        [("List", "Repeat")] = new(IntrinsicConstructorKind.ListRepeat, 2, null),
        [("Bytes", "FromHex")] = new(IntrinsicConstructorKind.BytesFromHex, null, "Bytes"),
        [("Bytes", "FromString")] = new(IntrinsicConstructorKind.BytesFromString, null, "Bytes"),
        [("Zone", "FixedOffset")] = new(IntrinsicConstructorKind.ZoneFixedOffset, 2, "Zone"),
        [("Zone", "Of")] = new(IntrinsicConstructorKind.ZoneOf, 1, "Zone"),
        [("CalendarDuration", "Of")] = new(IntrinsicConstructorKind.CalendarDurationOf, 3, "CalendarDuration"),
        [("CalendarDuration", "Years")] = new(IntrinsicConstructorKind.CalendarDurationYears, 1, "CalendarDuration"),
        [("CalendarDuration", "Months")] = new(IntrinsicConstructorKind.CalendarDurationMonths, 1, "CalendarDuration"),
        [("CalendarDuration", "Days")] = new(IntrinsicConstructorKind.CalendarDurationDays, 1, "CalendarDuration"),
    };

    private static readonly Dictionary<(string Head, string Member), string> Values = new()
    {
        [("Bytes", "Empty")] = "Bytes",
        [("Uuid", "Empty")] = "Uuid",
    };

    internal static IReadOnlyCollection<(string Head, string Member)> IntrinsicConstructorNames { get; } =
        new ReadOnlyCollection<(string, string)>([.. Constructors.Keys]);

    internal static IReadOnlyCollection<(string Head, string Member)> IntrinsicValueNames { get; } =
        new ReadOnlyCollection<(string, string)>([.. Values.Keys]);

    internal static string? IntrinsicValueDenotes(string head, string member) =>
        Values.TryGetValue((head, member), out var denotes) ? denotes : null;

    /// <summary>The type the built-in value <paramref name="head"/>.<paramref name="member"/> denotes, such as
    /// <c>Bytes.Empty</c> or <c>Zone.Utc</c>, or null.</summary>
    internal static string? BuiltInValueDenotes(string head, string member) =>
        IntrinsicValueDenotes(head, member)
        ?? (Analysis.BuiltInConstructors.Named(head, member) is { IsValue: true } ? head : null);

    /// <summary>The constructor <paramref name="head"/>.<paramref name="member"/> names when it takes
    /// <paramref name="arguments"/> arguments, or null.</summary>
    internal static Signature? SignatureOf(string head, string member, int arguments) =>
        Constructors.TryGetValue((head, member), out var signature)
        && (signature.Arity is null || signature.Arity == arguments)
            ? signature
            : null;

    internal static string? IntrinsicConstructorDenotes(string head, string member, int arguments) =>
        SignatureOf(head, member, arguments)?.Denotes;
}
