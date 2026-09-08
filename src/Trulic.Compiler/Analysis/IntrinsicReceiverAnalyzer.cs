using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Parsing;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses an intrinsic member the receiver's TYPE does not carry
/// (<c>TRULIC2120</c>, #810).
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
    /// What the receiver carries instead. The list is the whole help an author
    /// needs, and the suggestion is the half that closes the reported case: a
    /// map's key test is <c>containsKey</c>, one edit away from the
    /// <c>contains</c> that was written.
    /// </summary>
    private static string Message(IntrinsicReceivers.Refusal refusal)
    {
        var carried = IntrinsicReceivers.MembersOf(refusal.Receiver);
        if (carried.Count == 0)
        {
            return $"'{refusal.Member}' is not a member of '{refusal.Receiver}'. "
                + $"'{refusal.Receiver}' carries no intrinsic member; every value carries 'text'.";
        }

        var suggestion = Suggestion(refusal.Member, carried);
        return $"'{refusal.Member}' is not a member of '{refusal.Receiver}'. "
            + $"'{refusal.Receiver}' carries {string.Join(", ", carried)}."
            + (suggestion is null ? "" : $" Did you mean '{suggestion}'?");
    }

    /// <summary>
    /// The member the author probably meant: a typo of the one they wrote, or
    /// the one that EXTENDS it.
    /// <para>
    /// Edit distance alone misses the case this rule was filed for.
    /// <c>containsKey</c> is three edits from <c>contains</c>, past the distance
    /// a typo is allowed, and yet it is the exact operation the author asked for
    /// on a map. A carried member the written name is a prefix of is not a
    /// near-miss spelling; it is the same word, qualified.
    /// </para>
    /// </summary>
    private static string? Suggestion(string written, IReadOnlyList<string> carried) =>
        Suggestions.ClosestKeyword(written, [.. carried])
        ?? carried.FirstOrDefault(name =>
            name.Length > written.Length
            && name.StartsWith(written, StringComparison.Ordinal));
}
