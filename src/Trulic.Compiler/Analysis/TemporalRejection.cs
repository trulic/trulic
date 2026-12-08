using System.Collections.Generic;
using System.Linq;

namespace Trulic.Compiler.Analysis;

internal static class TemporalRejection
{
    public static string Describe(TemporalMembers.Member member) =>
        $"`{TemporalMembers.Spelling(member)}` on a `{member.Receiver}`";

    public static bool IsCarriedBy(string? owner, ChannelSet channels) =>
        channels.Groups.Any(group => group.DeclaringModule == VariantDomains.BuiltInModule
            && group.Name == owner
            && group.EffectiveVariants.All(kind => channels.Carries(group, kind.Name)));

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
