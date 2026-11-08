using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>The executable command and fact-group owners of a transitions block.</summary>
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

    public static string FactTarget(string host, HandlesGroup group) => host + ".handles:" + group.Union.Name;

    public static bool IsPlain(TransitionArrow arrow) => arrow.Inherited
        ? arrow.Checks.Count == 0 && arrow.WithUpdates.Count == 0
        : TransitionChains.IsPlain(arrow);

    internal static TransitionArrow ProjectedArrow(TransitionsBlock block, TransitionEntry entry, TransitionArrow arrow) =>
        !arrow.Inherited ? arrow : arrow with
        {
            Location = TransitionDecoration.SiteOf(block, entry, arrow), End = IsPlain(arrow) ? null : entry.End,
            TargetVariant = null, EnteredCase = null, Guard = null,
        };

    public static IEnumerable<Owner> Of(ModuleDecl module)
    {
        foreach (var declaration in module.Declarations)
        {
            var (name, block) = declaration switch
            {
                ShapeDecl s => (s.Name, s.Transitions),
                EntityDecl e => (e.Name, e.Transitions),
                UnionDecl u => (u.Name, u.Transitions),
                _ => ("", (TransitionsBlock?)null),
            };
            if (block is null) continue;
            var host = module.Name + "." + name;
            foreach (var entry in block.Entries)
                yield return new Owner(CommandTarget(host, block, entry), host, block, entry, null);
            foreach (var group in block.Handles)
                yield return new Owner(FactTarget(host, group), host, block, null, group);
        }
    }
}
