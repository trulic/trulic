using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Tests.Testing;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>Lowers every module of the repository's own Trulic system, the one its root <c>trulic.json</c> names,
/// to the core IR.</summary>
public sealed class CoreLoweringCorpusTests
{
    private static readonly Lazy<Corpus> System = new(Load);

    private sealed record Corpus(
        IReadOnlyList<ModuleDecl> Modules, IReadOnlyList<string> Paths, TrulicProjectConfig Config, IReadOnlyList<CoreModule> Lowered);

    private static Corpus Load()
    {
        var root = TrulicRoot.Open(Path.Combine(GoldenFile.RepoRoot(), TrulicProjectConfigLoader.FileName));
        Assert.False(root.HasErrors, string.Join("\n", root.Diagnostics));
        var paths = root.Sources.OrderBy(path => path, StringComparer.Ordinal).ToList();
        var modules = paths.Select(path => TrulicParser.Parse(File.ReadAllText(path))).ToList();
        return new Corpus(modules, paths, root.Config, CoreLowerer.Lower(HirBinder.Bind(modules)));
    }

    [Fact]
    public void EveryModuleLowers_WithNoUnresolvedNode_AndUniqueLocalIds()
    {
        var corpus = System.Value;
        Assert.Equal(corpus.Modules.Select(module => module.Name), corpus.Lowered.Select(module => module.Name));

        var unresolved = corpus.Lowered
            .SelectMany(module => CoreWalk.DescendantsAndSelf(module).OfType<CoreUnresolved>()
                .Select(node => $"{module.Name}:{node.Origin.Location.Line}:{node.Origin.Location.Column} {node.Reason}"))
            .ToList();
        Assert.True(unresolved.Count == 0, string.Join("\n", unresolved));

        var collisions = corpus.Lowered
            .SelectMany(module => LocalOwners(module).Select(owner => (module.Name, owner.Name, owner.Locals)))
            .Where(owner => owner.Locals.Select(local => local.Id).Distinct().Count() != owner.Locals.Length
                || !owner.Locals.Select(local => local.Id).SequenceEqual(Enumerable.Range(0, owner.Locals.Length)))
            .Select(owner => $"{owner.Item1}.{owner.Item2}")
            .ToList();
        Assert.True(collisions.Count == 0, string.Join("\n", collisions));
    }

    [Fact]
    public void EveryLocalAReferenceReads_IsDeclaredByItsBody()
    {
        var corpus = System.Value;
        var strays = new List<string>();
        foreach (var module in corpus.Lowered)
            foreach (var (name, locals, roots) in LocalOwners(module))
            {
                var declared = locals.ToHashSet();
                foreach (var read in roots.SelectMany(CoreWalk.DescendantsAndSelf).OfType<CoreLocalRef>())
                    if (!declared.Contains(read.Local))
                        strays.Add($"{module.Name}.{name}: {read.Local} at {read.Origin.Location.Line}");
            }
        Assert.True(strays.Count == 0, string.Join("\n", strays.Take(50)));
    }

    /// <summary>The walk yields every node a node holds: each property whose value is a node, or a list of nodes.</summary>
    [Fact]
    public void CoreWalk_YieldsEveryNodeValuedMember_OfEveryNode()
    {
        var gaps = new List<string>();
        foreach (var node in System.Value.Lowered.SelectMany(CoreWalk.DescendantsAndSelf))
        {
            var held = node.GetType().GetProperties()
                .Where(property => property.GetIndexParameters().Length == 0 && property.Name != "EqualityContract")
                .SelectMany(property => property.GetValue(node) switch
                {
                    CoreNode child => [child],
                    System.Collections.IEnumerable list and not string => list.OfType<CoreNode>(),
                    _ => [],
                })
                .ToList();
            var walked = CoreWalk.Children(node).ToList();
            if (held.Count != walked.Count || !held.All(child => walked.Any(other => ReferenceEquals(other, child))))
                gaps.Add(node.GetType().Name);
        }
        Assert.True(gaps.Count == 0, string.Join("\n", gaps.Distinct()));
    }

    /// <summary>The structural flag agrees with the landing catches the emitter writes: one per function body and one
    /// per function's checks that need it. <c>CoreLowererTests</c> holds the functions whose landings do reject.</summary>
    [Fact]
    public void NeedsLandingCatch_MatchesTheCatchesTheEmitterWrites()
    {
        var corpus = System.Value;
        var emitted = CodeGenPipeline.EmitProject(corpus.Modules, corpus.Paths, corpus.Config).ToList();
        var catchText = $"catch ({EmittedTypeNames.LandingRejectionException} __landing)";
        var written = emitted.Sum(source => Regex.Matches(source.SourceText, Regex.Escape(catchText)).Count);

        var flagged = corpus.Lowered.SelectMany(module => module.DeclarationsOf<CoreFunction>()
            .SelectMany(function => new[]
            {
                (Name: $"{module.Name}.{function.Name} (checks)", Needs: function.ChecksNeedLandingCatch),
                (Name: $"{module.Name}.{function.Name} (body)", Needs: function.Body?.NeedsLandingCatch == true),
            }))
            .Where(site => site.Needs)
            .Select(site => site.Name)
            .ToList();
        Assert.True(written == flagged.Count, $"emitted {written} landing catches; the core IR flags {flagged.Count}:\n{string.Join("\n", flagged)}");
    }

    private static IEnumerable<(string Name, ImmutableArray<CoreLocal> Locals, IEnumerable<CoreNode> Roots)> LocalOwners(CoreModule module)
    {
        foreach (var declaration in module.Declarations)
        {
            switch (declaration)
            {
                case CoreFunction function:
                    yield return (function.Name, function.Locals, [.. function.Checks, .. function.Body is null ? [] : new CoreNode[] { function.Body }]);
                    foreach (var owner in RowOwners(function.Name, function.Verify, function.Forall)) yield return owner;
                    break;
                case CoreTypeAlias alias:
                    yield return (alias.Name, alias.Locals, alias.Checks);
                    foreach (var owner in RowOwners(alias.Name, alias.Verify, [])) yield return owner;
                    break;
                case CoreRecordDecl record:
                    yield return (record.Name, record.Locals, record.Checks);
                    if (record.Transitions is { } machine)
                        foreach (var owner in MachineOwners(record.Name, machine)) yield return owner;
                    break;
                case CoreUnion { Transitions: { } unionMachine } union:
                    foreach (var owner in MachineOwners(union.Name, unionMachine)) yield return owner;
                    break;
                case CoreProjection projection:
                    yield return (projection.Name, projection.Locals, [projection.Init, .. projection.Handlers]);
                    break;
            }
        }
    }

    private static IEnumerable<(string, ImmutableArray<CoreLocal>, IEnumerable<CoreNode>)> MachineOwners(string owner, CoreStateMachine machine)
    {
        if (machine.Init is { } init)
            yield return ($"{owner}.init", init.Locals, [init]);
        foreach (var operation in machine.Operations)
            yield return ($"{owner}.{operation.Name}", operation.Locals, [operation]);
        foreach (var handler in machine.Facts.SelectMany(dispatch => dispatch.Handlers))
            yield return ($"{owner}.{handler.Operation.Name}", handler.Operation.Locals, [handler]);
        foreach (var row in RowOwners(owner, machine.Verify, machine.Forall)) yield return row;
    }

    private static IEnumerable<(string, ImmutableArray<CoreLocal>, IEnumerable<CoreNode>)> RowOwners(
        string owner, ImmutableArray<CoreVerifyBlock> verify, ImmutableArray<CoreForallBlock> forall)
    {
        foreach (var row in verify.SelectMany(block => block.Rows))
            yield return ($"{owner} row {row.Origin.Location.Line}", row.Locals, [row]);
        foreach (var block in forall)
            yield return ($"{owner} forall {block.Name}", block.Locals, [block]);
    }
}
