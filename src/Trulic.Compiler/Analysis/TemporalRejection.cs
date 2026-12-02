using System.Collections.Generic;
using System.Linq;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// How a diagnostic NAMES a rejecting member of a time value, derived from
/// <see cref="TemporalMembers"/> rather than written at each site.
/// <para>
/// The wording was #797's — "converts a `LocalDateTime` upward" — and #798 put a
/// second member behind it. A calendar shift converts nothing and goes nowhere
/// upward, so the sentence was false of the member an author was reading it
/// about, and it printed the argument's type in lower case, a spelling the
/// language does not have.
/// </para>
/// <para>
/// The TOTAL sibling is named because it is the whole reason the rejecting
/// member has a separate name. The only other place it is offered is the
/// TRULIC2107 remedy, which an author who reached this diagnostic never saw:
/// they wrote the member rather than the operator.
/// </para>
/// </summary>
internal static class TemporalRejection
{
    /// <summary>The member and the receiver it hangs off — <c>`.plus(CalendarDuration)`
    /// on a `Date`</c>.</summary>
    public static string Describe(TemporalMembers.Member member) =>
        $"`{TemporalMembers.Spelling(member)}` on a `{member.Receiver}`";

    public static bool IsCarriedBy(string? owner, ChannelSet channels) =>
        channels.Groups.Any(group => group.DeclaringModule == VariantDomains.BuiltInModule
            && group.Name == owner
            && group.EffectiveVariants.All(kind => channels.Carries(group, kind.Name)));

    /// <summary>
    /// The clause naming the total member(s) an author can write instead, or
    /// empty when the table offers none.
    /// </summary>
    public static string OrWriteTheTotalOne(TemporalMembers.Member member)
    {
        var siblings = TemporalMembers.TotalSiblingsOf(member)
            .Select(s => $"`{s}`")
            .ToList();
        return siblings.Count == 0
            ? ""
            : $". {Join(siblings)} {(siblings.Count == 1 ? "is" : "are")} total";
    }

    private static string Join(List<string> parts) =>
        parts.Count == 1
            ? parts[0]
            : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1];
}
