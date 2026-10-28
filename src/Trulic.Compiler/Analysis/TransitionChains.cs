using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The guarded chains of a transition (#744). The arrows of one transition are
/// read top down, and the first whose source matches and whose <c>when</c>
/// holds is taken. The arrows that list a source form that source's chain. A
/// chain closes on an unguarded arrow; a chain with no unguarded arrow closes
/// only on the transition's <c>otherwise rejects</c>, and without one it is
/// TRULIC2097. A creation transition has one chain, keyed <see cref="Init"/>;
/// a whole-record block's command has one too, keyed <see cref="Any"/>.
/// </summary>
internal static class TransitionChains
{
    /// <summary>The chain key of a creation transition's arrows.</summary>
    internal const string Init = "init";

    /// <summary>The chain key of a whole-record command's arrows (#744),
    /// which all start from <c>_</c>, the record's one state.</summary>
    internal const string Any = "_";

    /// <summary>The sources a transition lists, in order of first appearance.</summary>
    internal static IReadOnlyList<string> Sources(TransitionEntry entry)
    {
        var sources = new List<string>();
        foreach (var arrow in entry.Arrows)
            foreach (var source in SourcesOf(arrow))
                if (!sources.Contains(source))
                    sources.Add(source);
        return sources;
    }

    /// <summary>The chain keys one arrow belongs to.</summary>
    internal static IEnumerable<string> SourcesOf(TransitionArrow arrow) =>
        arrow.FromInit ? [Init] : arrow.FromAny ? [Any] : arrow.SourceVariants;

    /// <summary>The arrows of one source's chain, top down.</summary>
    internal static IReadOnlyList<TransitionArrow> Chain(TransitionEntry entry, string source) =>
        entry.Arrows.Where(arrow => SourcesOf(arrow).Contains(source)).ToList();

    /// <summary>The sources whose chain no unguarded arrow closes. Each one
    /// falls through to <c>otherwise</c>, or is a TRULIC2097 error.</summary>
    internal static IReadOnlyList<string> OpenSources(TransitionEntry entry) =>
        Sources(entry)
            .Where(source => Chain(entry, source).All(arrow => arrow.Guard is not null))
            .ToList();

    /// <summary>The entry's name, with its place in the block where the name
    /// is overloaded (#744), so two overloads' claim functions and chain rows
    /// do not collide.</summary>
    internal static string OverloadName(TransitionsBlock block, TransitionEntry entry) =>
        block.Entries.Count(e => e.Name == entry.Name) > 1
            ? $"{entry.Name}_{block.Entries.ToList().IndexOf(entry)}"
            : entry.Name;

    /// <summary>
    /// The name a chain's verification rows are filed under (#744): the
    /// module-qualified name of the declaration whose block holds the
    /// transition, then its <see cref="OverloadName"/>. The chain generator
    /// files each row under it and the coverage matrix reads the row back
    /// under it, so the two build it here and cannot drift.
    /// </summary>
    internal static string ChainOwner(string owner, TransitionsBlock block, TransitionEntry entry) =>
        owner + "." + OverloadName(block, entry);

    /// <summary>
    /// The name a fact's chain rows are filed under (#744): the declaration
    /// that holds the block, then the group's union and the variant, since
    /// two groups may name a variant alike. A fact is never named like a
    /// command (TRULIC2003), and has no overloads. The chain generator files
    /// each row under it and the docs read it back, as for
    /// <see cref="ChainOwner"/>.
    /// </summary>
    internal static string FactChainOwner(string owner, HandlesGroup group, string variant) =>
        $"{owner}.{group.Union.Name}.{variant}";

    /// <summary>
    /// Whether an arrow is plain (#744): no <c>when</c> guard, no
    /// <c>with</c>, no payload on its target and no <c>check</c>, as
    /// <c>Off =&gt; On</c> or <c>_ =&gt; unchanged</c>. Such an arrow says
    /// all there is to say about itself: outside a guarded chain it owes no
    /// row and the mutation step does not step its target, and the step
    /// never reorders it against another plain arrow. A target that is a
    /// value entering a type case (#744 with #1241, D8; Codex 4401337120),
    /// a function's result, an <c>if</c>, a <c>match</c> or a name a pattern
    /// or a parameter binds, carries a payload: <paramref name="entered"/>
    /// reads the case such a target enters where analysis has not yet
    /// written <see cref="TransitionArrow.EnteredCase"/>.
    /// </summary>
    internal static bool IsPlain(TransitionArrow arrow, Func<AstNode, string?>? entered = null) =>
        arrow.Guard is null && arrow.WithUpdates.Count == 0 && arrow.Checks.Count == 0
        && arrow.TargetVariant is not (CallExpr or ConstructExpr or IfExpr or MatchExpr)
        && (arrow.TargetVariant is not { } target || (arrow.EnteredCase ?? entered?.Invoke(target)) is null);

    /// <summary>Whether any arrow of the transition carries a guard.</summary>
    internal static bool IsGuarded(TransitionEntry entry) =>
        entry.Arrows.Any(arrow => arrow.Guard is not null);

    /// <summary>
    /// The syntactic rules of a block's chains (#744): a chain over a listed
    /// source must close (TRULIC2097, the rule <c>match</c> has); an arrow an
    /// earlier unguarded arrow of the same source already takes is unreachable
    /// (TRULIC2049); an <c>otherwise</c> no chain falls through to is
    /// unreachable too. A guard that an earlier guard implies is a shadow only
    /// the solver can see; the fallthrough proof reports it.
    /// </summary>
    internal static IEnumerable<Diagnostic> Diagnose(
        string declKind, string declName, TransitionsBlock transitions)
    {
        foreach (var entry in transitions.Entries)
        {
            // A decorating block's entry runs its union's chains, which the
            // union's block answers for (#744, Q5).
            if (entry.Arrows.Any(arrow => arrow.Inherited))
                continue;
            var open = OpenSources(entry);
            if (entry.OtherwiseRejects is null)
            {
                foreach (var source in open)
                {
                    var from = Named(source);
                    yield return new Diagnostic(
                        DiagnosticCodes.GuardedArmCannotCloseMatch,
                        $"Transition '{entry.Name}' in {declKind} '{declName}' does not close its chain from {from}: " +
                            "every arrow from it carries a `when` guard, so when the guards are false no arrow " +
                            "is taken, and `NotAllowed` is only for a state the transition does not list",
                        DiagnosticSeverity.Error,
                        Chain(entry, source)[^1].Location)
                    {
                        Help = "end the chain with an unguarded arrow, or end the transition's block with " +
                            "`otherwise rejects E.Member`",
                    };
                }
            }
            else if (open.Count == 0)
            {
                yield return new Diagnostic(
                    DiagnosticCodes.UnreachableMatchArm,
                    $"The `otherwise` of transition '{entry.Name}' in {declKind} '{declName}' is never reached: " +
                        "every chain closes on an unguarded arrow",
                    DiagnosticSeverity.Warning,
                    entry.OtherwiseLocation ?? entry.OtherwiseRejects.Location)
                {
                    Help = "remove the `otherwise`, or put a `when` guard on the arrow that closes the chain",
                };
            }

            foreach (var arrow in entry.Arrows)
            {
                // A creation chain closed before its last arrow is TRULIC2163's.
                var dead = SourcesOf(arrow)
                    .Where(source => source != Init && ArmShadowed(entry, arrow, source))
                    .ToList();
                if (dead.Count == 0)
                    continue;
                var from = string.Join(", ", dead.Select(Named));
                yield return new Diagnostic(
                    DiagnosticCodes.UnreachableMatchArm,
                    $"An arrow of transition '{entry.Name}' in {declKind} '{declName}' is never taken from {from}: " +
                        "an earlier arrow from there has no `when` guard and is taken first",
                    DiagnosticSeverity.Warning,
                    arrow.Location)
                {
                    Help = "move the arrow above the unguarded one, or remove it",
                };
            }
        }
    }

    private static string Named(string source) => source switch
    {
        Init => "`init`",
        Any => "`_`",
        _ => $"'{source}'",
    };

    /// <summary>Whether an earlier unguarded arrow of the transition already
    /// takes <paramref name="source"/>, so <paramref name="arrow"/>'s arm for it
    /// is dead. The emitter leaves such an arm out: a C# switch refuses an arm
    /// an earlier one subsumes (CS8510).</summary>
    internal static bool ArmShadowed(TransitionEntry entry, TransitionArrow arrow, string source)
    {
        foreach (var earlier in entry.Arrows)
        {
            if (ReferenceEquals(earlier, arrow))
                return false;
            if (earlier.Guard is null && SourcesOf(earlier).Contains(source))
                return true;
        }
        return false;
    }

    /// <summary>Whether every arm of <paramref name="arrow"/> is dead.</summary>
    internal static bool Shadowed(TransitionEntry entry, TransitionArrow arrow) =>
        SourcesOf(arrow).All(source => ArmShadowed(entry, arrow, source));

    /// <summary>
    /// The fact's form of <see cref="ArmShadowed"/> (#744): whether an earlier
    /// unguarded arrow of <paramref name="variant"/>, read top down across
    /// every member of <paramref name="group"/> that names it, leaves
    /// <paramref name="state"/> first, so <paramref name="arrow"/>'s arm from
    /// it is dead. <c>_</c> leaves every state; a whole record's one state is
    /// null, which only <c>_</c> leaves. <c>Apply</c> has no such arm, so the
    /// graph and the docs leave it out too.
    /// </summary>
    internal static bool FactArmShadowed(HandlesGroup group, string variant, TransitionArrow arrow, string? state)
    {
        foreach (var (_, earlier) in TransitionFacts.ArrowsOf(group, variant))
        {
            if (ReferenceEquals(earlier, arrow))
                return false;
            if (earlier.Guard is null && TransitionFacts.Leaves(earlier, state))
                return true;
        }
        return false;
    }

    /// <summary>
    /// The states a fact's arrow is taken from (#744): its listed sources, or
    /// for <c>_</c> every one of <paramref name="states"/>, less each that an
    /// earlier unguarded arrow takes first. On a whole record
    /// (<paramref name="states"/> null) a <c>_</c> arrow is taken from the
    /// record's one state, listed as <see cref="Any"/>, unless an earlier
    /// <c>_</c> takes it. Empty for an arrow that is never taken.
    /// </summary>
    internal static IReadOnlyList<string> FactArmSources(
        HandlesGroup group, string variant, TransitionArrow arrow, IReadOnlyList<string>? states)
    {
        if (arrow.FromAny && states is null)
            return FactArmShadowed(group, variant, arrow, null) ? [] : [Any];
        var sources = arrow.FromAny ? states! : arrow.SourceVariants;
        return [.. sources.Where(source => !FactArmShadowed(group, variant, arrow, source))];
    }
}
