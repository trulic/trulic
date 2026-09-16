using System.Collections.Generic;
using System.Linq;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The whole <c>&lt;BuiltIn&gt;.</c> surface a module may write for a built-in
/// SCALAR that carries compile-time constructors (#795, #798, ADR-0029), and
/// the single owner of it.
/// <para>
/// A built-in type name is one <c>UndefinedReferenceAnalyzer</c> never reports
/// a member of, so nothing stands between <c>Zone.&lt;anything&gt;</c> or
/// <c>CalendarDuration.&lt;anything&gt;</c> and the emitter. So this table is
/// not a convenience. It is the only thing that keeps those spellings closed.
/// <see cref="BuiltInConstructorAnalyzer"/> refuses every member absent from
/// it, with one exception it does not own:
/// <see cref="IntrinsicMemberCalls.UniversalProjectionNames"/> keeps
/// <c>Zone.Utc.text</c> legal, because that projection lowers without reading
/// the receiver's type.
/// </para>
/// <para>
/// Each runtime type carries public members this table does not name —
/// <c>Zone.Named</c>, <c>Zone.Project</c>, <c>CalendarDuration.OfMonths</c> —
/// because emitted code lives in another assembly and calls them. A module
/// that could write one would reach a run-time throw or a wrong answer through
/// a program that passed analysis AND Roslyn, which is the tier #791 records.
/// </para>
/// <para>
/// A VALUE receiver of one of these types is another spelling, and this table
/// does not govern it. <see cref="MemberSurfaceAnalyzer"/> closes that surface
/// and reports <c>TRULIC2123</c> for a member the language does not declare.
/// <c>probes/739-zone-value-receiver-reads-the-host</c> pins that boundary.
/// </para>
/// </summary>
public static class BuiltInConstructors
{
    /// <summary>
    /// One constructor: its member name, how many arguments it takes, and
    /// whether it is written as a VALUE rather than a call.
    /// </summary>
    /// <param name="IsValue">
    /// <c>Zone.Utc</c> names a value, so it takes no parentheses and
    /// <c>Zone.Utc()</c> is refused. A call entry's bare spelling is refused
    /// for the mirror reason.
    /// </param>
    public readonly record struct Constructor(string Name, int Arity, bool IsValue);

    /// <summary>
    /// One built-in type's whole constructor surface, with the two sentences a
    /// refusal needs.
    /// </summary>
    /// <param name="Alternative">
    /// What an author reaches for when no constructor is the answer. It is
    /// appended to the refusal for an unknown member.
    /// </param>
    /// <param name="MemberAlternative">
    /// What an author reaches for when the spelling read a MEMBER off a
    /// constructed value rather than naming a constructor.
    /// </param>
    public readonly record struct Owner(
        string Name,
        string Alternative,
        string MemberAlternative,
        IReadOnlyList<Constructor> Constructors);

    /// <summary>
    /// The built-in scalars that carry a constructor surface.
    /// <para>
    /// <c>Zone</c>: <c>Utc</c> and <c>FixedOffset</c> are total and read no
    /// bundled data; <c>Of</c> names a zone of the bundled release and takes a
    /// string LITERAL, checked at compile time.
    /// </para>
    /// <para>
    /// <c>CalendarDuration</c>: four spellings of one value, and every one
    /// takes ordinary expressions — a span is usually computed, so a literal
    /// requirement would put the common case outside the language.
    /// <c>Years</c> is <c>Months</c> times twelve rather than a fourth count,
    /// and it is here because <c>Of(n, 0, 0)</c> is the construction a reader
    /// guesses wrong: every slot is an <c>Integer</c>, so a year count written
    /// in the month position is a program no diagnostic can refuse.
    /// </para>
    /// </summary>
    public static IReadOnlyList<Owner> All { get; } =
    [
        new(
            "Zone",
            "A zone chosen at run time arrives as a `Zone` parameter.",
            "`.text` renders one. A zone chosen at run time arrives as a `Zone` parameter. "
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
            "`.text` renders one. A span is added to a calendar day with `date.plus(span)` or "
                + "`date.plusClamping(span)`, and `a.calendarDurationUntil(b)` measures one.",
            [
                new("Of", 3, IsValue: false),
                new("Years", 1, IsValue: false),
                new("Months", 1, IsValue: false),
                new("Days", 1, IsValue: false),
            ]),
    ];

    /// <summary>The type names this table closes.</summary>
    public static IReadOnlyList<string> Owners { get; } =
        All.Select(o => o.Name).ToList();

    /// <summary>The surface of <paramref name="owner"/>, or null when no
    /// built-in of that name carries constructors.</summary>
    public static Owner? Of(string? owner) =>
        owner is null ? null : All.Cast<Owner?>().FirstOrDefault(o => o!.Value.Name == owner);

    /// <summary>The constructor <paramref name="member"/> names on
    /// <paramref name="owner"/>, or null when that type carries no such
    /// constructor.</summary>
    public static Constructor? Named(string? owner, string? member) =>
        member is null || Of(owner) is not { } found
            ? null
            : found.Constructors.Cast<Constructor?>().FirstOrDefault(c => c!.Value.Name == member);

    /// <summary>The <c>(owner, member)</c> pairs written as a CALL, so a gate
    /// can cross them against the table the emitter actually lowers
    /// from.</summary>
    public static IReadOnlyCollection<(string Owner, string Member)> CallNames { get; } =
        All.SelectMany(o => o.Constructors.Where(c => !c.IsValue).Select(c => (o.Name, c.Name)))
            .ToList();
}
