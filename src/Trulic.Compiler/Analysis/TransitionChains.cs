using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

internal static class TransitionChains
{
    internal const string Init = "init";

    internal const string Any = "_";

    internal static IReadOnlyList<string> Sources(BoundTransitionEntry entry)
    {
        var sources = new List<string>();
        foreach (var arrow in entry.Arrows)
            foreach (var source in SourcesOf(arrow))
                if (!sources.Contains(source))
                    sources.Add(source);
        return sources;
    }

    internal static IReadOnlyList<string> Sources(TransitionSyntax entry)
    {
        var sources = new List<string>();
        foreach (var arrow in entry.Arrows)
            foreach (var source in SourcesOf(arrow))
                if (!sources.Contains(source))
                    sources.Add(source);
        return sources;
    }

    internal static IEnumerable<string> SourcesOf(BoundTransitionArrow arrow)
    {
        if (arrow.FromInit) return [Init];
        if (arrow.FromAny) return [Any];
        return arrow.Sources;
    }

    internal static IEnumerable<string> SourcesOf(TransitionArrowSyntax arrow)
    {
        if (arrow.FromInit) return [Init];
        if (arrow.FromAny) return [Any];
        return TransitionPatterns.SourceStates(arrow);
    }

    internal static IReadOnlyList<BoundTransitionArrow> Chain(BoundTransitionEntry entry, string source) =>
        entry.Arrows.Where(arrow => SourcesOf(arrow).Contains(source)).ToList();

    internal static IReadOnlyList<TransitionArrowSyntax> Chain(TransitionSyntax entry, string source) =>
        entry.Arrows.Where(arrow => SourcesOf(arrow).Contains(source)).ToList();

    internal static IReadOnlyList<string> OpenSources(BoundTransitionEntry entry) =>
        Sources(entry)
            .Where(source => Chain(entry, source).All(arrow => arrow.Guard is not null))
            .ToList();

    internal static IReadOnlyList<string> OpenSources(TransitionSyntax entry) =>
        Sources(entry)
            .Where(source => Chain(entry, source).All(arrow => arrow.Guard is not null))
            .ToList();

    internal static string CommandKey(string name, bool overloaded, bool creation, IEnumerable<string> types) =>
        overloaded ? $"{(creation ? "init " : "")}{name}({string.Join(", ", types)})" : name;

    // A written command such as Take_0 must never share an evidence target with an overload.
    internal static string OverloadName(string name, int index) =>
        name + "@" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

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
        return OverloadName(entry.Name, index);
    }

    internal static string OverloadName(TransitionsBlockSyntax block, TransitionSyntax entry)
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
        return OverloadName(name, index);
    }

    internal static string ChainOwner(string owner, BoundTransitions block, BoundTransitionEntry entry) =>
        owner + "." + OverloadName(block, entry);

    internal static string ChainOwner(string owner, TransitionsBlockSyntax block, TransitionSyntax entry) =>
        owner + "." + OverloadName(block, entry);

    internal static string FactChainOwner(string owner, BoundHandlesGroup group, string variant) =>
        $"{owner}.{group.Union.Head}.{variant}";

    internal static string FactChainOwner(string owner, FactGroupSyntax group, string variant) =>
        $"{owner}.{group.Union?.Name}.{variant}";

    internal static bool IsPlain(
        TransitionArrowSyntax arrow, Func<SyntaxNode, string?>? entered = null, TransitionTargets.EnteredCases? cases = null) =>
        arrow.Guard is null && arrow.WithUpdates.Count == 0 && arrow.Checks.Count == 0 && arrow.Events.Count == 0
        && arrow.TargetVariant is not (CallExpressionSyntax or ConstructExpressionSyntax or TernaryExpressionSyntax or MatchExpressionSyntax)
        && (arrow.TargetVariant is not { } target || (cases?.Of(arrow) ?? entered?.Invoke(target.Node)) is null);

    internal static bool IsPlain(
        BoundTransitionArrow arrow, Func<BoundExpr, string?>? entered = null, TransitionTargets.EnteredCases? cases = null) =>
        arrow.Guard is null && arrow.Updates.Length == 0 && arrow.Checks.Length == 0 && arrow.Events.IsEmpty
        && (arrow.Target is not { } target
            || (HirBinder.Unwrap(target) is not (BoundCall or BoundRecord or BoundConditional or BoundMatch)
                && (cases?.Of(arrow) ?? entered?.Invoke(target)) is null));

    internal static IEnumerable<Diagnostic> Diagnose(
        string declKind, string declName, TransitionsBlockSyntax transitions)
    {
        foreach (var entry in transitions.Entries)
        {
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
                    entry.OtherwiseLocation ?? entry.OtherwiseRejects.Location)
                {
                    Help = "remove the `otherwise`, or put a `when` guard on the arrow that closes the chain",
                };
            }

            foreach (var arrow in entry.Arrows)
            {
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

    internal static bool ArmShadowed(TransitionSyntax entry, TransitionArrowSyntax arrow, string source)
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

    internal static bool Shadowed(BoundTransitionEntry entry, BoundTransitionArrow arrow) =>
        SourcesOf(arrow).All(source => ArmShadowed(entry, arrow, source));

    internal static bool Shadowed(TransitionSyntax entry, TransitionArrowSyntax arrow) =>
        SourcesOf(arrow).All(source => ArmShadowed(entry, arrow, source));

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
        FactGroupSyntax group, string variant, TransitionArrowSyntax arrow, string? state)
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
        BoundHandlesGroup group, string variant, BoundTransitionArrow arrow, IReadOnlyList<string>? states)
    {
        if (arrow.FromAny && states is null)
            return FactArmShadowed(group, variant, arrow, null) ? [] : [Any];
        IEnumerable<string> sources = arrow.FromAny ? states! : arrow.Sources;
        return [.. sources.Where(source => !FactArmShadowed(group, variant, arrow, source))];
    }

    internal static IReadOnlyList<string> FactArmSources(
        FactGroupSyntax group, string variant, TransitionArrowSyntax arrow, IReadOnlyList<string>? states)
    {
        if (arrow.FromAny && states is null)
            return FactArmShadowed(group, variant, arrow, null) ? [] : [Any];
        var sources = arrow.FromAny ? states! : TransitionPatterns.SourceStates(arrow);
        return [.. sources.Where(source => !FactArmShadowed(group, variant, arrow, source))];
    }
}
