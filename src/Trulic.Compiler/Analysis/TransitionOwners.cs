using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public static class TransitionOwners
{
    public sealed record Owner(string Target, string Host, TransitionsBlockSyntax Block,
        TransitionSyntax? Command, FactGroupSyntax? Facts)
    {
        public IEnumerable<TransitionArrowSyntax> Arrows => Command is { } command
            ? command.Arrows
            : Facts!.Facts.SelectMany(f => f.Arrows);

        internal int Complexity(ModuleAnalysis analysis) => 1 + Chains().Sum(chain => System.Math.Max(0, chain.Count - 1))
            + Arrows.Where(a => a.Guard is not null).Sum(a => CyclomaticComplexity.OfCondition(a.Guard!, analysis))
            + Arrows.Sum(a => a.Checks.Sum(check => CyclomaticComplexity.OfCheck(check, analysis))
                + (a.TargetVariant is null ? 0 : CyclomaticComplexity.ComputeNodeComplexity(a.TargetVariant, analysis))
                + a.Events.Sum(value => CyclomaticComplexity.ComputeNodeComplexity(value, analysis))
                + a.WithUpdates.Sum(update => update.Value is null ? 0 : CyclomaticComplexity.ComputeNodeComplexity(update.Value, analysis)))
            + (Command is { OtherwiseRejects: { } otherwise } ? CyclomaticComplexity.ComputeNodeComplexity(otherwise, analysis) : 0);

        private IEnumerable<IReadOnlyList<TransitionArrowSyntax>> Chains()
        {
            if (Command is { } command)
            {
                foreach (var source in TransitionChains.Sources(command))
                    yield return TransitionChains.Chain(command, source);
            }
            else
            {
                foreach (var variant in TransitionFacts.VariantsNamed(Facts!))
                {
                    var arrows = TransitionFacts.ArrowsOf(Facts!, variant).Select(p => p.Arrow).ToList();
                    foreach (var source in arrows.SelectMany(TransitionChains.SourcesOf).Distinct())
                        yield return arrows.Where(a => a.FromAny || TransitionChains.SourcesOf(a).Contains(source)).ToList();
                }
            }
        }
    }

    internal static string CommandTarget(string host, BoundTransitions block, BoundTransitionEntry command) =>
        TransitionChains.ChainOwner(host, block, command);

    public static string CommandTarget(string host, TransitionsBlockSyntax block, TransitionSyntax command) =>
        TransitionChains.ChainOwner(host, block, command);

    internal static string FactTarget(string host, BoundHandlesGroup group) => host + ".handles:" + group.Union.Head;

    public static string FactTarget(string host, FactGroupSyntax group) => host + ".handles:" + group.Union?.Name;

    internal static bool IsPlain(TransitionArrowSyntax arrow, TransitionTargets.EnteredCases? cases = null) =>
        TransitionChains.IsPlain(arrow, cases: cases);

    internal static bool IsPlain(BoundTransitionArrow arrow, TransitionTargets.EnteredCases? cases = null) => arrow.Inherited
        ? arrow.Checks.IsEmpty && arrow.Updates.IsEmpty && arrow.Events.IsEmpty
        : TransitionChains.IsPlain(arrow, cases: cases);

    /// <summary>The target and the host of each owner <see cref="Of"/> gives over <paramref name="modules"/> with each
    /// decorating block folded in, read from the blocks as written.</summary>
    public static IEnumerable<(string Target, string Host)> Targets(IReadOnlyList<ParsedModule> modules) =>
        TargetsByModule(modules).Select(entry => (entry.Target, entry.Host));

    internal static IEnumerable<(string Target, string Host)> Targets(IReadOnlyList<BoundModule> modules) =>
        TargetsByModule(modules).Select(entry => (entry.Target, entry.Host));

    /// <inheritdoc cref="Targets(IReadOnlyList{ParsedModule})"/>
    internal static IEnumerable<(int ModuleIndex, string Target, string Host)> TargetsByModule(IReadOnlyList<ParsedModule> modules)
    {
        var fold = TransitionDecoration.Fold(modules);
        for (var i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            if (VariantDomains.TryModuleSyntax(module) is not { } syntax)
                continue;
            foreach (var declaration in syntax.Declarations)
            {
                var (name, block) = HostBlock(declaration);
                if (block is null) continue;
                var host = module.Name + "." + name;
                if (fold.Of(declaration) is { } decoration)
                {
                    if (decoration.Refused) continue;
                    foreach (var lent in decoration.Transitions)
                        yield return (i, host + "." + decoration.NameOf(lent), host);
                }
                else
                    foreach (var entry in block.Entries)
                        yield return (i, CommandTarget(host, block, entry), host);
                foreach (var group in block.Handles)
                    yield return (i, FactTarget(host, group), host);
            }
        }
    }

    internal static IEnumerable<(int ModuleIndex, string Target, string Host)> TargetsByModule(IReadOnlyList<BoundModule> modules)
    {
        for (var i = 0; i < modules.Count; i++)
            foreach (var owner in BoundTransitionOwner.Of(modules[i]))
                yield return (i, owner.Target, owner.Host);
    }

    private static (string Name, TransitionsBlockSyntax? Block) HostBlock(DeclarationSyntax declaration) => declaration switch
    {
        RecordDeclarationSyntax r => (r.Name ?? "", r.Transitions),
        UnionDeclarationSyntax u => (u.Name ?? "", u.Transitions),
        _ => ("", null),
    };

    public static IEnumerable<Owner> Of(ParsedModule module)
    {
        if (VariantDomains.TryModuleSyntax(module) is not { } syntax)
            yield break;
        foreach (var declaration in syntax.Declarations)
        {
            var (name, block) = HostBlock(declaration);
            if (block is null) continue;
            var host = module.Name + "." + name;
            foreach (var entry in block.Entries)
                yield return new Owner(CommandTarget(host, block, entry), host, block, entry, null);
            foreach (var group in block.Handles)
                yield return new Owner(FactTarget(host, group), host, block, null, group);
        }
    }
}
