using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

public static class TransitionOwners
{
    public sealed record Owner(string Target, string Host, TransitionsBlock Block,
        TransitionEntry? Command, HandlesGroup? Facts)
    {
        public IEnumerable<TransitionArrow> Arrows => Command is { } command
            ? command.Arrows.Any(arrow => arrow.Inherited) ? command.Arrows.Take(1).Select(arrow => ProjectedArrow(Block, command, arrow)) : command.Arrows
            : Facts!.Facts.SelectMany(f => f.Arrows);

        internal int Complexity(ModuleAnalysis analysis) => 1 + Chains().Sum(chain => System.Math.Max(0, chain.Count - 1))
            + Arrows.Where(a => !a.Inherited && a.Guard is not null).Sum(a => CyclomaticComplexity.OfCondition(a.Guard!, analysis))
            + Arrows.Sum(a => a.Checks.Sum(check => CyclomaticComplexity.OfCheck(check, analysis))
                + (a.TargetVariant is null ? 0 : CyclomaticComplexity.ComputeNodeComplexity(a.TargetVariant, analysis))
                + a.WithUpdates.Sum(update => CyclomaticComplexity.ComputeNodeComplexity(update.Value, analysis)))
            + (Command is { } command ? new[] { command } : Facts!.Facts)
                .Where(entry => entry.LentFrom is null && entry.OtherwiseRejects is not null)
                .Sum(entry => CyclomaticComplexity.ComputeNodeComplexity(entry.OtherwiseRejects!, analysis));

        private IEnumerable<IReadOnlyList<TransitionArrow>> Chains()
        {
            if (Command is { } command)
            {
                if (command.Arrows.Any(arrow => arrow.Inherited))
                {
                    yield return command.Arrows.Take(1).ToList();
                    yield break;
                }
                foreach (var source in TransitionChains.Sources(command))
                    yield return TransitionChains.Chain(command, source);
            }
            else
                foreach (var variant in TransitionFacts.VariantsNamed(Facts!))
                {
                    var arrows = TransitionFacts.ArrowsOf(Facts!, variant).Select(p => p.Arrow).ToList();
                    foreach (var source in arrows.SelectMany(TransitionChains.SourcesOf).Distinct())
                        yield return arrows.Where(a => a.FromAny || TransitionChains.SourcesOf(a).Contains(source)).ToList();
                }
        }
    }

    public static string CommandTarget(string host, TransitionsBlock block, TransitionEntry command) =>
        TransitionChains.ChainOwner(host, block, command);

    internal static string CommandTarget(string host, BoundTransitions block, BoundTransitionEntry command) =>
        TransitionChains.ChainOwner(host, block, command);

    public static string CommandTarget(string host, Syntax.Views.TransitionsBlockSyntax block, Syntax.Views.TransitionSyntax command) =>
        TransitionChains.ChainOwner(host, block, command);

    public static string FactTarget(string host, HandlesGroup group) => host + ".handles:" + group.Union.Name;

    internal static string FactTarget(string host, BoundHandlesGroup group) => host + ".handles:" + group.Union.Head;

    public static string FactTarget(string host, Syntax.Views.FactGroupSyntax group) => host + ".handles:" + group.Union?.Name;

    internal static bool IsPlain(TransitionArrow arrow, TransitionTargets.EnteredCases? cases = null) => arrow.Inherited
        ? arrow.Checks.Count == 0 && arrow.WithUpdates.Count == 0
        : TransitionChains.IsPlain(arrow, cases: cases);

    internal static bool IsPlain(BoundTransitionArrow arrow, TransitionTargets.EnteredCases? cases = null) => arrow.Inherited
        ? arrow.Checks.Length == 0 && arrow.Updates.Length == 0
        : TransitionChains.IsPlain(arrow, cases: cases);

    internal static TransitionArrow ProjectedArrow(TransitionsBlock block, TransitionEntry entry, TransitionArrow arrow) =>
        !arrow.Inherited ? arrow : arrow with
        {
            Location = TransitionDecoration.SiteOf(block, entry, arrow), End = IsPlain(arrow) ? null : entry.End,
            TargetVariant = null, Guard = null,
        };

    /// <summary>The target and the host of each owner <see cref="Of"/> gives over <paramref name="modules"/> with each
    /// decorating block folded in, read from the blocks as written.</summary>
    public static IEnumerable<(string Target, string Host)> Targets(IReadOnlyList<ModuleDecl> modules) =>
        TargetsByModule(modules).Select(entry => (entry.Target, entry.Host));

    internal static IEnumerable<(string Target, string Host)> Targets(IReadOnlyList<BoundModule> modules) =>
        TargetsByModule(modules).Select(entry => (entry.Target, entry.Host));

    /// <inheritdoc cref="Targets(IReadOnlyList{ModuleDecl})"/>
    internal static IEnumerable<(int ModuleIndex, string Target, string Host)> TargetsByModule(IReadOnlyList<ModuleDecl> modules)
    {
        var fold = TransitionDecoration.Fold(modules);
        for (var i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            foreach (var declaration in module.Declarations)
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

    private static (string Name, TransitionsBlock? Block) HostBlock(AstNode declaration) => declaration switch
    {
        ShapeDecl s => (s.Name, s.Transitions),
        EntityDecl e => (e.Name, e.Transitions),
        UnionDecl u => (u.Name, u.Transitions),
        _ => ("", null),
    };

    public static IEnumerable<Owner> Of(ModuleDecl module)
    {
        foreach (var declaration in module.Declarations)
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
