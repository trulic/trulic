using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Tests.Testing;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>Lowers every module of the repository's own Trulic projects, the members its root <c>trulic.json</c>
/// lists (ADR-0050), to the core IR.</summary>
public sealed class CoreLoweringCorpusTests
{
    private static readonly Lazy<Corpus> System = new(Load);

    private sealed record Corpus(
        IReadOnlyList<ModuleDecl> Modules, IReadOnlyList<string> Paths, TrulicProjectConfig Config, IReadOnlyList<CoreModule> Lowered);

    private static Corpus Load()
    {
        var root = TrulicRoot.Open(Path.Combine(GoldenFile.RepoRoot(), TrulicProjectConfigLoader.FileName));
        Assert.False(root.HasErrors, string.Join("\n", root.Diagnostics));
        // Module names are unique across the members (TRULIC2060), so they bind as one set.
        var paths = root.Members.SelectMany(member => member.Sources).OrderBy(path => path, StringComparer.Ordinal).ToList();
        Assert.NotEmpty(paths);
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

    private static readonly Lazy<IReadOnlyList<(string Name, CoreModule Lowered)>> Documented = new(LoadDocumented);

    /// <summary>Every module a documentation page shows as a working program, each lowered on its own.</summary>
    private static IReadOnlyList<(string Name, CoreModule Lowered)> LoadDocumented() =>
        [.. DocsSnippetsCompilationTests.AllSnippets(GoldenFile.RepoRoot())
            .Where(snippet => !snippet.IsIgnored && snippet.DemonstratedFailure is null)
            .Select(snippet => (Name: $"{snippet.RelativePath}#{snippet.BlockIndex}", Parsed: TrulicParser.TryParse(DocSnippetChecker.Prepare(snippet.Code)).Module))
            .Where(snippet => snippet.Parsed is not null)
            .Select(snippet => (snippet.Name, CoreLowerer.Lower(SemanticAnalyzer.Analyze([snippet.Parsed!]).Hir.Single())))];

    [Fact]
    public void EveryDocumentedModule_LowersWithNoUnresolvedNode()
    {
        var unresolved = Documented.Value
            .SelectMany(module => CoreWalk.DescendantsAndSelf(module.Lowered).OfType<CoreUnresolved>()
                .Select(node => $"{module.Name} {node.Origin.Location.Line}:{node.Origin.Location.Column} {node.Reason}"))
            .ToList();
        Assert.True(unresolved.Count == 0, string.Join(Environment.NewLine, unresolved));
    }

    /// <summary>A C# writer reads every value's type from the core IR, and never meets a member of a built-in type as a
    /// field read: such a member is a built-in operation of the receiver.</summary>
    [Fact]
    public void EveryValueIsTyped_AndEveryBuiltInMemberIsAnIntrinsicRead()
    {
        var modules = System.Value.Lowered.Select(module => (module.Name, Lowered: module)).Concat(Documented.Value).ToList();
        var untyped = modules
            .SelectMany(module => CoreWalk.DescendantsAndSelf(module.Lowered).OfType<CoreExpr>()
                .Where(value => value.Type is null && value is not CoreBlock { Result: null })
                .Select(value => $"{module.Name} {value.Origin.Location.Line}:{value.Origin.Location.Column} {value.GetType().Name}"))
            .ToList();
        Assert.True(untyped.Count == 0, string.Join(Environment.NewLine, untyped.Take(80)));
        var untypedLocals = modules
            .SelectMany(module => LocalOwners(module.Lowered)
                .SelectMany(owner => owner.Locals.Where(local => local.Type is null).Select(local => $"{module.Name}.{owner.Name} {local}")))
            .ToList();
        Assert.True(untypedLocals.Count == 0, string.Join(Environment.NewLine, untypedLocals.Take(80)));

        var fieldReads = modules
            .SelectMany(module => CoreWalk.DescendantsAndSelf(module.Lowered).OfType<CoreMember>()
                .Where(member => member.Object.Type is { } owner
                    && module.Lowered.Source.Analysis.ResolveBaseType(owner) is { Base.Identity: Analysis.BoundTypeIdentity.BuiltIn } resolved
                    && !(resolved.AliasHops > 0 && member.Member == "Value"))
                .Select(member => $"{module.Name} {member.Origin.Location.Line}:{member.Origin.Location.Column} .{member.Member}"))
            .ToList();
        Assert.True(fieldReads.Count == 0, string.Join(Environment.NewLine, fieldReads.Take(80)));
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

    /// <summary>The structural flag agrees with the landing catches the emitter writes, per function across both the
    /// repository corpus and a fixture with caller-rejecting landings.</summary>
    [Fact]
    public void NeedsLandingCatch_MatchesTheCatchesTheEmitterWrites()
    {
        var corpus = System.Value;
        AssertLandingCatchesMatch(corpus.Modules, corpus.Paths, corpus.Config, corpus.Lowered);

        const string fixture = """
            module Core.LandingParity

            error NumError {
              Bad
            }

            type Positive: Integer
              check value > 0 rejects NumError.Bad

            shape Box {
              Count: Integer

              check Count > 0 rejects NumError.Bad
            }

            shape Holder {
              Inner: Box
            }

            pure Direct(n: Integer): Positive
              rejects NumError
              verify "ok" {
                (1) == 1
                (0) rejects NumError.Bad
              }
            {
              return Positive(n);
            }

            pure Builds(n: Integer): Box
              rejects NumError
              verify "ok" {
                (1) is { Count: 1 }
                (0) rejects NumError.Bad
              }
            {
              return Box { Count: n };
            }

            pure NestedWith(h: Holder, n: Integer): Holder
              rejects NumError
              verify "ok" {
                (Holder { Inner: Box { Count: 1 } }, 2) is { Inner: Box { Count: 2 } }
              }
            {
              return h with { Inner.Count: n };
            }

            pure Free(n: Integer): Integer
              verify "ok" {
                (1) == 2
              }
            {
              return n + 1;
            }
            """;
        var parsed = new[] { TrulicParser.Parse(fixture) };
        var lowered = CoreLowerer.Lower(HirBinder.Bind(parsed));
        var fixtureCatches = AssertLandingCatchesMatch(parsed, ["landing-parity.trulic"], null, lowered);
        Assert.Equal(["Core.LandingParity.Builds", "Core.LandingParity.Direct"], fixtureCatches.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
    }

    private static Dictionary<string, int> AssertLandingCatchesMatch(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> paths,
        TrulicProjectConfig? config,
        IReadOnlyList<CoreModule> lowered)
    {
        var emitted = CodeGenPipeline.EmitProject(modules, paths, config).ToList();
        var catchText = $"catch ({EmittedTypeNames.LandingRejectionException} __landing)";
        // Generated functions emit as public static methods; catches inside a module belong to the preceding public method.
        var methodHeader = new Regex(@"^\s*public\s+static\s+.+?\s+([A-Za-z_][A-Za-z0-9_]*)\s*(?:<[^>]+>)?\s*\(", RegexOptions.Compiled);
        var namespaceHeader = new Regex(@"^\s*namespace\s+([A-Za-z0-9_.]+)", RegexOptions.Compiled);

        var writtenByMethod = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var source in emitted)
        {
            string? currentNamespace = null;
            string? currentMethod = null;
            foreach (var line in source.SourceText.Split('\n'))
            {
                if (namespaceHeader.Match(line) is { Success: true } ns)
                    currentNamespace = ns.Groups[1].Value;
                else if (methodHeader.Match(line) is { Success: true } method)
                    currentMethod = method.Groups[1].Value;
                if (line.Contains(catchText, StringComparison.Ordinal))
                {
                    Assert.NotNull(currentMethod);
                    var key = currentNamespace is null ? currentMethod! : $"{currentNamespace}.{currentMethod}";
                    writtenByMethod[key] = writtenByMethod.TryGetValue(key, out var count) ? count + 1 : 1;
                }
            }
        }

        var flaggedByMethod = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var module in lowered)
            foreach (var function in module.DeclarationsOf<CoreFunction>())
            {
                var count = (function.ChecksNeedLandingCatch ? 1 : 0) + (function.Body?.NeedsLandingCatch == true ? 1 : 0);
                if (count > 0)
                    flaggedByMethod[$"{module.Name}.{function.Name}"] = count;
            }

        Assert.Equal(
            writtenByMethod.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToList(),
            flaggedByMethod.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToList());
        return writtenByMethod;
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
