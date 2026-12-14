using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

internal static class TransitionChains
{
    internal const string Init = "init";

    internal const string Any = "_";

    internal static IReadOnlyList<string> Sources(TransitionEntry entry)
    {
        var sources = new List<string>();
        foreach (var arrow in entry.Arrows)
            foreach (var source in SourcesOf(arrow))
                if (!sources.Contains(source))
                    sources.Add(source);
        return sources;
    }

    internal static IReadOnlyList<string> Sources(BoundTransitionEntry entry)
    {
        var sources = new List<string>();
        foreach (var arrow in entry.Arrows)
            foreach (var source in SourcesOf(arrow))
                if (!sources.Contains(source))
                    sources.Add(source);
        return sources;
    }

    internal static IReadOnlyList<string> Sources(Syntax.Views.TransitionSyntax entry)
    {
        var sources = new List<string>();
        foreach (var arrow in entry.Arrows)
            foreach (var source in SourcesOf(arrow))
                if (!sources.Contains(source))
                    sources.Add(source);
        return sources;
    }

    internal static IEnumerable<string> SourcesOf(TransitionArrow arrow) =>
        arrow.FromInit ? [Init] : arrow.FromAny ? [Any] : arrow.SourceVariants;

    internal static IEnumerable<string> SourcesOf(BoundTransitionArrow arrow)
    {
        if (arrow.FromInit) return [Init];
        if (arrow.FromAny) return [Any];
        return arrow.Sources;
    }

    internal static IEnumerable<string> SourcesOf(Syntax.Views.TransitionArrowSyntax arrow)
    {
        if (arrow.FromInit) return [Init];
        if (arrow.FromAny) return [Any];
        return TransitionPatterns.SourceStates(arrow);
    }

    internal static IReadOnlyList<TransitionArrow> Chain(TransitionEntry entry, string source) =>
        entry.Arrows.Where(arrow => SourcesOf(arrow).Contains(source)).ToList();

    internal static IReadOnlyList<BoundTransitionArrow> Chain(BoundTransitionEntry entry, string source) =>
        entry.Arrows.Where(arrow => SourcesOf(arrow).Contains(source)).ToList();

    internal static IReadOnlyList<Syntax.Views.TransitionArrowSyntax> Chain(Syntax.Views.TransitionSyntax entry, string source) =>
        entry.Arrows.Where(arrow => SourcesOf(arrow).Contains(source)).ToList();

    internal static IReadOnlyList<string> OpenSources(TransitionEntry entry) =>
        Sources(entry)
            .Where(source => Chain(entry, source).All(arrow => arrow.Guard is not null))
            .ToList();

    internal static IReadOnlyList<string> OpenSources(BoundTransitionEntry entry) =>
        Sources(entry)
            .Where(source => Chain(entry, source).All(arrow => arrow.Guard is not null))
            .ToList();

    internal static IReadOnlyList<string> OpenSources(Syntax.Views.TransitionSyntax entry) =>
        Sources(entry)
            .Where(source => Chain(entry, source).All(arrow => arrow.Guard is not null))
            .ToList();

    internal static string OverloadName(TransitionsBlock block, TransitionEntry entry) =>
        block.Entries.Count(e => e.Name == entry.Name) > 1
            ? $"{entry.Name}_{block.Entries.ToList().IndexOf(entry)}"
            : entry.Name;

    internal static string OverloadName(BoundTransitions block, BoundTransitionEntry entry)
    {
        if (block.Entries.Count(e => e.Name == entry.Name) <= 1)
            return entry.Name;
        var index = -1;
        for (var i = 0; i < block.Entries.Length; i++)
        {
            if (ReferenceEquals(block.Entries[i], entry))
            {
                index = i;
                break;
            }
        }
        return $"{entry.Name}_{index}";
    }

    internal static string OverloadName(Syntax.Views.TransitionsBlockSyntax block, Syntax.Views.TransitionSyntax entry)
    {
        var name = entry.Name ?? "";
        if (block.Entries.Count(e => e.Name == entry.Name) <= 1)
            return name;
        var index = -1;
        for (var i = 0; i < block.Entries.Count; i++)
        {
            if (block.Entries[i].Equals(entry))
            {
                index = i;
                break;
            }
        }
        return $"{name}_{index}";
    }

    internal static string ChainOwner(string owner, TransitionsBlock block, TransitionEntry entry) =>
        owner + "." + OverloadName(block, entry);

    internal static string ChainOwner(string owner, BoundTransitions block, BoundTransitionEntry entry) =>
        owner + "." + OverloadName(block, entry);

    internal static string ChainOwner(string owner, Syntax.Views.TransitionsBlockSyntax block, Syntax.Views.TransitionSyntax entry) =>
        owner + "." + OverloadName(block, entry);

    internal static string FactChainOwner(string owner, HandlesGroup group, string variant) =>
        $"{owner}.{group.Union.Name}.{variant}";

    internal static string FactChainOwner(string owner, BoundHandlesGroup group, string variant) =>
        $"{owner}.{group.Union.Head}.{variant}";

    internal static string FactChainOwner(string owner, Syntax.Views.FactGroupSyntax group, string variant) =>
        $"{owner}.{group.Union?.Name}.{variant}";

    internal static bool IsPlain(
        TransitionArrow arrow, Func<AstNode, string?>? entered = null, TransitionTargets.EnteredCases? cases = null) =>
        arrow.Guard is null && arrow.WithUpdates.Count == 0 && arrow.Checks.Count == 0
        && arrow.TargetVariant is not (CallExpr or ConstructExpr or IfExpr or MatchExpr)
        && (arrow.TargetVariant is not { } target || (cases?.Of(arrow) ?? entered?.Invoke(target)) is null);

    internal static bool IsPlain(
        BoundTransitionArrow arrow, Func<BoundExpr, string?>? entered = null, TransitionTargets.EnteredCases? cases = null) =>
        arrow.Guard is null && arrow.Updates.Length == 0 && arrow.Checks.Length == 0
        && (arrow.Target is not { } target
            || (HirBinder.Unwrap(target) is not (BoundCall or BoundRecord or BoundConditional or BoundMatch)
                && (cases?.Of(arrow) ?? entered?.Invoke(target)) is null));

    internal static IEnumerable<Diagnostic> Diagnose(
        string declKind, string declName, TransitionsBlock transitions)
    {
        foreach (var entry in transitions.Entries)
        {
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

    internal static IEnumerable<Diagnostic> Diagnose(
        string declKind, string declName, BoundTransitions transitions)
    {
        if (transitions.Decorating)
            yield break;
        foreach (var entry in transitions.Entries)
        {
            if (entry.Arrows.Any(arrow => arrow.Inherited))
                continue;
            var open = OpenSources(entry);
            if (entry.OtherwiseRejects is null)
            {
                foreach (var source in open)
                {
                    var from = Named(source);
                    var chain = Chain(entry, source);
                    yield return new Diagnostic(
                        DiagnosticCodes.GuardedArmCannotCloseMatch,
                        $"Transition '{entry.Name}' in {declKind} '{declName}' does not close its chain from {from}: " +
                            "every arrow from it carries a `when` guard, so when the guards are false no arrow " +
                            "is taken, and `NotAllowed` is only for a state the transition does not list",
                        DiagnosticSeverity.Error,
                        chain[chain.Count - 1].Location)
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
                    BoundTransitions.OtherwiseSite(entry)?.Location ?? entry.OtherwiseRejects.Location)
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

    internal static bool ArmShadowed(BoundTransitionEntry entry, BoundTransitionArrow arrow, string source)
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

    internal static bool ArmShadowed(Syntax.Views.TransitionSyntax entry, Syntax.Views.TransitionArrowSyntax arrow, string source)
    {
        foreach (var earlier in entry.Arrows)
        {
            if (earlier.Equals(arrow))
                return false;
            if (earlier.Guard is null && SourcesOf(earlier).Contains(source))
                return true;
        }
        return false;
    }

    internal static bool Shadowed(TransitionEntry entry, TransitionArrow arrow) =>
        SourcesOf(arrow).All(source => ArmShadowed(entry, arrow, source));

    internal static bool Shadowed(BoundTransitionEntry entry, BoundTransitionArrow arrow) =>
        SourcesOf(arrow).All(source => ArmShadowed(entry, arrow, source));

    internal static bool Shadowed(Syntax.Views.TransitionSyntax entry, Syntax.Views.TransitionArrowSyntax arrow) =>
        SourcesOf(arrow).All(source => ArmShadowed(entry, arrow, source));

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

    internal static bool FactArmShadowed(BoundHandlesGroup group, string variant, BoundTransitionArrow arrow, string? state)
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

    internal static bool FactArmShadowed(
        Syntax.Views.FactGroupSyntax group, string variant, Syntax.Views.TransitionArrowSyntax arrow, string? state)
    {
        foreach (var (_, earlier) in TransitionFacts.ArrowsOf(group, variant))
        {
            if (earlier.Equals(arrow))
                return false;
            if (earlier.Guard is null && TransitionFacts.Leaves(earlier, state))
                return true;
        }
        return false;
    }

    internal static IReadOnlyList<string> FactArmSources(
        HandlesGroup group, string variant, TransitionArrow arrow, IReadOnlyList<string>? states)
    {
        if (arrow.FromAny && states is null)
            return FactArmShadowed(group, variant, arrow, null) ? [] : [Any];
        var sources = arrow.FromAny ? states! : arrow.SourceVariants;
        return [.. sources.Where(source => !FactArmShadowed(group, variant, arrow, source))];
    }

    internal static IReadOnlyList<string> FactArmSources(
        BoundHandlesGroup group, string variant, BoundTransitionArrow arrow, IReadOnlyList<string>? states)
    {
        if (arrow.FromAny && states is null)
            return FactArmShadowed(group, variant, arrow, null) ? [] : [Any];
        IEnumerable<string> sources = arrow.FromAny ? states! : arrow.Sources;
        return [.. sources.Where(source => !FactArmShadowed(group, variant, arrow, source))];
    }

    internal static IReadOnlyList<string> FactArmSources(
        Syntax.Views.FactGroupSyntax group, string variant, Syntax.Views.TransitionArrowSyntax arrow, IReadOnlyList<string>? states)
    {
        if (arrow.FromAny && states is null)
            return FactArmShadowed(group, variant, arrow, null) ? [] : [Any];
        var sources = arrow.FromAny ? states! : TransitionPatterns.SourceStates(arrow);
        return [.. sources.Where(source => !FactArmShadowed(group, variant, arrow, source))];
    }
}
