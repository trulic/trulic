using System.Collections.ObjectModel;

namespace Trulic.Compiler.Lowering;

/// <summary>The built-in constructors and values a qualified name like <c>Bytes.FromHex</c> or
/// <c>Uuid.Empty</c> denotes: each one's arity and the type it builds. The emitter keys its C# lowering
/// of each constructor by the same names.</summary>
internal static class IntrinsicConstructorTable
{
    internal sealed record Signature(int? Arity, string? Denotes);

    private static readonly Dictionary<(string Head, string Member), Signature> Constructors = new()
    {
        [("List", "Repeat")] = new(2, null),
        [("Bytes", "FromHex")] = new(null, "Bytes"),
        [("Bytes", "FromString")] = new(null, "Bytes"),
        [("Zone", "FixedOffset")] = new(2, "Zone"),
        [("Zone", "Of")] = new(1, "Zone"),
        [("CalendarDuration", "Of")] = new(3, "CalendarDuration"),
        [("CalendarDuration", "Years")] = new(1, "CalendarDuration"),
        [("CalendarDuration", "Months")] = new(1, "CalendarDuration"),
        [("CalendarDuration", "Days")] = new(1, "CalendarDuration"),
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
