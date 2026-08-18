using System.Collections.Generic;
using System.Linq;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The whole <c>Zone.</c> surface a module may write (#795, ADR-0029), and the
/// single owner of it.
/// <para>
/// <c>Zone</c> is a BUILT-IN type name, so <c>UndefinedReferenceAnalyzer</c>
/// never reports a member of it. Nothing else stands between
/// <c>Zone.&lt;anything&gt;</c> and the emitter. So this list is not a
/// convenience. It is the only thing that keeps that spelling closed.
/// <see cref="ZoneConstructorAnalyzer"/> refuses every member absent from it
/// there, with one exception it does not own.
/// <see cref="IntrinsicMemberCalls.UniversalProjectionNames"/> keeps
/// <c>Zone.Utc.text</c> legal. That projection lowers without reading the
/// receiver's type.
/// </para>
/// <para>
/// The runtime type carries public members this list does not name —
/// <c>Named</c>, <c>Project</c>, <c>OffsetAt</c> — because emitted code lives
/// in another assembly and calls them. A module that could write one of those
/// would reach a run-time throw through a program that passed analysis AND
/// Roslyn, which is the tier #791 records. <c>ZoneSurfaceRefusalTests</c>
/// executes that case rather than stopping at either gate.
/// </para>
/// <para>
/// A <c>Zone</c>-typed VALUE receiver is another spelling, and this list does
/// not govern it. <c>z.Id</c> on a parameter <c>z: Zone</c> passes analysis
/// and Roslyn, and reads the host member. That route is #739, and
/// <c>probes/739-zone-value-receiver-reads-the-host</c> pins it.
/// </para>
/// </summary>
public static class ZoneConstructors
{
    /// <summary>
    /// One constructor: its member name, how many arguments it takes, and
    /// whether it is written as a VALUE rather than a call.
    /// </summary>
    /// <param name="IsValue">
    /// <c>Zone.Utc</c> names a value, so it takes no parentheses and
    /// <c>Zone.Utc()</c> is refused. Every other entry is a call, and its bare
    /// spelling is refused for the mirror reason.
    /// </param>
    public readonly record struct Constructor(string Name, int Arity, bool IsValue);

    /// <summary>
    /// The three constructors. <c>Utc</c> and <c>FixedOffset</c> are total and
    /// read no bundled data; <c>Of</c> names a zone of the bundled release and
    /// takes a string LITERAL, checked at compile time.
    /// </summary>
    public static IReadOnlyList<Constructor> All { get; } =
    [
        new("Utc", 0, IsValue: true),
        new("FixedOffset", 2, IsValue: false),
        new("Of", 1, IsValue: false),
    ];

    /// <summary>The constructor <paramref name="member"/> names, or null when
    /// <c>Zone</c> carries no such constructor.</summary>
    public static Constructor? Named(string? member) =>
        member is null ? null : All.Cast<Constructor?>().FirstOrDefault(c => c!.Value.Name == member);

    /// <summary>The members written as a CALL, so a gate can cross them
    /// against the table the emitter actually lowers from.</summary>
    public static IReadOnlyCollection<string> CallNames { get; } =
        All.Where(c => !c.IsValue).Select(c => c.Name).ToList();
}
