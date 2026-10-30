using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Parsing;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses an intrinsic member the receiver's TYPE does not carry
/// (<c>TRULIC2122</c>, #810).
///
/// <para>Every intrinsic name is reserved for every receiver, so
/// <c>m.contains(k)</c> over a <c>Map</c> and <c>s.map(f)</c> over a
/// <c>String</c> pass a name-only check and reach the host, which is the first
/// thing to object — CS1929 for the first, and for the second a
/// <c>TrulicList&lt;char&gt;</c> no Trulic slot accepts. The receiver decides
/// which members exist, and <see cref="IntrinsicReceivers"/> owns that table.
/// </para>
///
/// <para>POSITIVE determination on the receiver. A receiver the binder does not
/// resolve to a built-in yields no site and no diagnostic: a false refusal is a
/// legal program turned away, which is the expensive failure for a hard error.
/// </para>
///
/// <para>Two neighbouring rules own cells this one leaves alone.
/// <see cref="TemporalMemberAnalyzer"/> takes every call-spelled time member on
/// every receiver, and it names the types the member DOES live on.
/// <see cref="BytesReceiverAnalyzer"/> takes every member on a byte string, and
/// it says why a binary value is not a sequence. One mistake earns one
/// report.</para>
/// </summary>
public static class IntrinsicReceiverAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
        => module is null
            ? []
            : Analyze(module, ModuleAnalysis.Build(module, allModules ?? [module]));

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));

        var diagnostics = new List<Diagnostic>();
        foreach (var entry in IntrinsicReceivers.Collect(module, analysis))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.IntrinsicMemberReceiver,
                Message(entry.Value),
                DiagnosticSeverity.Error,
                entry.Key.Location));
        }
        return diagnostics;
    }

    /// <summary>
    /// The fault, the type the author WROTE, and what that type carries.
    /// <para>
    /// An alias is named beside its base. The rule answers for the base,
    /// because that is where the member lives, but the author declared
    /// <c>email: Email</c> and a refusal written only in terms of <c>String</c>
    /// drops the domain's own vocabulary at the one moment it is being taught.
    /// </para>
    /// </summary>
    private static string Message(IntrinsicReceivers.Refusal refusal)
    {
        // A map's entry has no spelling (§3.12), so it is described in words.
        var entry = MapEntry.DescribeName(refusal.Declared, '\'');
        var subject = entry
            ?? (string.Equals(refusal.Declared, refusal.Receiver, StringComparison.Ordinal)
                ? $"'{refusal.Receiver}'"
                : $"'{refusal.Declared}', an alias over '{refusal.Receiver}'");
        var carried = IntrinsicReceivers.MembersOf(refusal.Receiver);
        if (carried.Count == 0)
        {
            return $"'{refusal.Member}' is not a member of {subject}. "
                + (entry is null ? $"'{refusal.Receiver}'" : "An entry")
                + " carries no intrinsic member; every value carries 'Text'.";
        }

        var suggestion = Suggestion(refusal.Member, carried);
        var migration = IntrinsicReceivers.MigrationFor(refusal.Receiver, refusal.Member);
        return $"'{refusal.Member}' is not a member of {subject}. "
            + $"'{refusal.Receiver}' carries {Carried(carried)}."
            + (migration is not null ? $" {migration}"
                : suggestion is null ? "" : $" Did you mean '{suggestion}'?");
    }

    /// <summary>
    /// How many carried members a message names before it points at the
    /// reference instead.
    /// <para>
    /// The longest row runs to two hundred characters on one line, which is a
    /// vocabulary lesson rather than a diagnostic. The cap keeps the shape of
    /// the answer — these are the operations, and there are more — while §3.12
    /// stays the place that lists them.
    /// </para>
    /// </summary>
    private const int NamedCarriers = 6;

    private static string Carried(IReadOnlyList<string> carried) =>
        carried.Count <= NamedCarriers
            ? string.Join(", ", carried)
            : string.Join(", ", carried.Take(NamedCarriers))
                + $" and {carried.Count - NamedCarriers} more (the reference lists them)";

    /// <summary>
    /// The member the author probably meant: a typo of the one they wrote, or
    /// the one that is the same word at another length.
    /// <para>
    /// Edit distance alone misses the case this rule was filed for.
    /// <c>containsKey</c> is three edits from <c>contains</c>, past the distance
    /// a typo is allowed, and yet it is the exact operation the author asked for
    /// on a map. The relation is not a near-miss spelling; it is the same word,
    /// qualified — and it runs BOTH ways, because <c>xs.containsKey</c> on a
    /// list is that mistake mirrored and deserves the same pointer.
    /// </para>
    /// </summary>
    private static string? Suggestion(string written, IReadOnlyList<string> carried) =>
        Suggestions.ClosestKeyword(written, [.. carried])
        ?? carried.FirstOrDefault(name => SharesAStem(written, name));

    private static bool SharesAStem(string written, string carried) =>
        written.Length != carried.Length
        && (written.Length > carried.Length
            ? written.StartsWith(carried, StringComparison.Ordinal)
            : carried.StartsWith(written, StringComparison.Ordinal));
}
