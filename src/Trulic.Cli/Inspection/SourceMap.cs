using Trulic.Cli.Commands;
using Trulic.Cli.Build;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Verification;

namespace Trulic.Cli.Inspection;

internal sealed record Target(string Module, string Kind, string? Owner, string Key)
{
    public string Name => Kind == "module" ? Module : Owner is null ? $"{Module}.{Key}" : $"{Module}.{Owner}.{Key}";
    public string Selector => $"{Kind}:{Name}";
}

internal sealed record Declaration(Target Target, string Signature, BuildStamp Revision)
{
    public int? VerificationExamples { get; init; }
    public RulePaths? Paths { get; init; }
}

internal sealed record SourceMap(DocSystem Docs, List<Declaration> Declarations, RuleIndex Index, Dictionary<string, BuildStamp> Stamps)
{
    internal Declaration Select(string query)
    {
        static bool Matches(Target target, string name)
        {
            if (name == target.Selector || name == target.Name || name == target.Key) return true;
            if (target.Owner is null) return false;
            var key = target.Key;
            var end = key.IndexOf('(');
            if (end < 0) return false;
            var command = key[..end];
            var withoutTypes = target with { Key = command };
            return name == command || name == withoutTypes.Name || name == withoutTypes.Selector ||
                (command.StartsWith("init ", StringComparison.Ordinal) &&
                 (name == command[5..] || name == $"{target.Module}.{target.Owner}.{command[5..]}"));
        }

        var candidates = Declarations.Where(d => Matches(d.Target, query)).ToList();
        foreach (var module in Docs.Modules.Where(m => m.Name == query || $"module:{m.Name}" == query))
        {
            var stamp = Stamps[module.Name];
            candidates.Add(new(new(module.Name, "module", null, module.Name), $"module {module.Name}", stamp));
        }
        if (candidates.Count == 1) return candidates[0];
        if (candidates.Count == 0) throw new InvalidDataException("No such declaration. Run 'trulic map' to list the project.");
        throw new InvalidDataException("Ambiguous target. Choose one of " +
            string.Join(", ", candidates.Select(c => c.Target.Selector).Order(StringComparer.Ordinal)) + ".");
    }

    public static SourceMap Read(TrulicRoot root, bool inspect, CancellationToken token, List<VerifyRun>? replayRuns = null)
    {
        if (root.HasErrors) throw new InvalidDataException(CommandInput.ErrorCause(root));
        var members = new List<DocMemberBuild>();
        var declarations = new List<Declaration>();
        var stamps = new Dictionary<string, BuildStamp>(StringComparer.Ordinal);
        var index = new RuleIndex();
        var projects = root.IsWorkspace ? CompileCommand.InReferenceOrder(root.Members) : [root];
        foreach (var project in projects)
        {
            var run = Analyze(root, project, token, replay: replayRuns is not null);
            replayRuns?.Add(run);
            var config = run.Config ?? project.Config;
            if (inspect)
                foreach (var bound in run.Analysis!.Hir)
                    if (run.ModuleFiles.ContainsKey(bound.Name)) index.Read(bound);
            var build = DocSystemBuilder.Build(run.Modules, run.Analysis!, config,
                new DocRunFacts
                {
                    Toolchain = TrulicVersion.Current, ImplDigest = DocsOutput.ImplDigest(run),
                    ReviewDigest = !inspect ? null : DocsOutput.ReviewDigest(project.WithDocs(config.Docs.Formats, config.Docs.Source ?? DocsConfig.None), run),
                },
                run.ModuleFiles.Keys.ToHashSet(StringComparer.Ordinal));
            members.Add(new(Path.GetRelativePath(root.Directory, project.Directory).Replace('\\', '/'), build));
            var revision = build.System.Revision!;
            var stamp = new BuildStamp(revision.SourceDigest, EffectiveSetting.DigestOf(EffectiveSetting.Of(config)),
                revision.ImplDigest, revision.Toolchain);
            foreach (var module in build.System.Modules)
            {
                if (!stamps.TryAdd(module.Name, stamp)) throw new InvalidDataException($"Duplicate module {module.Name}.");
                declarations.AddRange(Entries(module, stamp));
            }
        }
        var docs = root.IsWorkspace ? DocSystemBuilder.Merge(members, root.Config.Trackers) : members.Single().Build.System;
        return new(docs, [.. declarations.OrderBy(d => d.Target.Name, StringComparer.Ordinal).ThenBy(d => d.Target.Kind, StringComparer.Ordinal)], index, stamps);
    }

    internal static VerifyRun Analyze(TrulicRoot root, TrulicRoot project, CancellationToken token, bool replay = false)
    {
        if (project.HasErrors) throw new InvalidDataException(CommandInput.ErrorCause(project));
        var boundaries = ProjectBoundaries.For(project);
        var sourcePaths = boundaries is null
            ? [.. project.Sources]
            : project.Sources.Concat(boundaries.ReferenceFiles).ToArray();
        var sources = new ParsedSource[sourcePaths.Length];
        if (sourcePaths.Length >= 4)
        {
            Parallel.For(0, sourcePaths.Length, new ParallelOptions { CancellationToken = token }, i =>
            {
                var path = sourcePaths[i];
                sources[i] = ParsedSource.Parse(path, File.ReadAllText(path));
            });
        }
        else
        {
            for (var i = 0; i < sourcePaths.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var path = sourcePaths[i];
                sources[i] = ParsedSource.Parse(path, File.ReadAllText(path));
            }
        }
        var config = project.Config;
        if (root.IsWorkspace)
        {
            var source = CliPolicy.CliPolicyFunctions.MemberSource(root.Config.Docs.Source ?? DocsConfig.None,
                config.Docs.MemberSource ?? DocsConfig.Embedded);
            config = project.WithDocs(root.Config.Docs.Formats, source).Config;
        }
        var run = VerifyRunner.RunParsed(sources, project.Directory, config, project.Directory, null, token,
            execute: false, projects: boundaries, claimedSubdirectories: project.ClaimedSubdirectories, reviewFiles: project.ReviewFiles);
        if (TrulicProjectConfigLoader.ApplyOverrides(run.ModuleDiagnostics, run.Config ?? config)
            .FirstOrDefault(d => d.Diagnostic.Severity == DiagnosticSeverity.Error &&
                !(replay && d.Diagnostic.Code is DiagnosticCodes.DecisionNeedsReview or DiagnosticCodes.DecisionUnconfirmed
                    or DiagnosticCodes.InvalidDecisionReview or DiagnosticCodes.DecisionApprovalLost))?.Diagnostic is { } error)
            throw new InvalidDataException($"Source analysis failed ({error.Code}). Run 'trulic check --errors-only'.");
        if (run.Analysis is null || sources.Any(s => s.Module is null))
            throw new InvalidDataException("Source analysis failed. Run 'trulic check --errors-only'.");
        return run;
    }

    private static IEnumerable<Declaration> Entries(DocModule m, BuildStamp stamp)
    {
        Declaration Entry(string kind, string name, string suffix = "", string? owner = null, string? key = null, string? prefix = null)
        {
            var target = new Target(m.Name, kind, owner, key ?? name);
            return new(target, $"{prefix ?? kind} {m.Name}.{(owner is null ? "" : owner + ".")}{name}{suffix}", stamp);
        }
        static string Fields(IEnumerable<DocField> fields) => string.Join(", ", fields.Select(f => $"{f.Name}: {f.Type}"));
        static string Types(IReadOnlyList<string> types) => types.Count == 0 ? "" : $"<{string.Join(", ", types)}>";
        static string Args(IEnumerable<DocParam> args, IReadOnlyList<string> caps) =>
            $"({string.Join(", ", args.Select(p => $"{p.Name}: {p.Type}"))})" + (caps.Count == 0 ? "" : $" using [{string.Join(", ", caps)}]");
        foreach (var t in m.Tags) yield return Entry("tag", t.Name, $"({Fields(t.Fields)})");
        foreach (var t in m.Types) yield return Entry("alias", t.Name, ": " + t.BaseType, prefix: "type");
        foreach (var t in m.Constants) yield return Entry("const", t.Name, ": " + t.Type);
        foreach (var t in m.Traits) yield return Entry("trait", t.Name, $" {{ {Fields(t.Fields)} }}");
        foreach (var t in m.Enums) yield return Entry("enum", t.Name, $" {{ {string.Join(", ", t.Members.Select(v => v.Name))} }}");
        foreach (var t in m.Errors) yield return Entry("error", t.Name, $" {{ {string.Join(", ", t.Variants.Select(v => v.Name))} }}");
        foreach (var t in m.Unions) yield return Entry("union", t.Name, Types(t.TypeParams) + $" {{ {string.Join(", ", t.Cases.Select(v => v.Name))} }}");
        foreach (var t in m.Shapes) yield return Entry("shape", t.Name, Types(t.TypeParams) + $" {{ {Fields(t.Fields)} }}");
        foreach (var t in m.Entities) yield return Entry("entity", t.Name, Types(t.TypeParams) + $" {{ {Fields(t.Fields)} }}");
        foreach (var f in m.Functions)
            yield return Entry("function", f.Name, Args(f.Params, []) + ": " + f.Returns +
                (f.Capabilities.Count == 0 ? "" : $" using [{string.Join(", ", f.Capabilities)}]") +
                (f.Rejects is null ? "" : " rejects " + f.Rejects), prefix: DocJson.NameOf(f.Kind)) with
                { VerificationExamples = f.Protected?.Examples.Sum(e => e.Count) ?? f.Verifications.Sum(b => b.Assertions.Count) };
        foreach (var (owner, graph) in m.Entities.Select(t => (t.Name, t.TransitionGraph))
            .Concat(m.Shapes.Select(t => (t.Name, t.TransitionGraph))).Concat(m.Unions.Select(t => (t.Name, t.TransitionGraph))))
        {
            if (graph is null) continue;
            var examples = graph.Verifications.SelectMany(b => b.Assertions).ToLookup(a => a.CommandKey);
            foreach (var command in graph.StateCommands.Concat(graph.Commands.Select(c => new DocCommandSignature(c.Name, c.Key, c.Params))))
                yield return Entry("transition", command.Key.StartsWith("init ", StringComparison.Ordinal) ? "init " + command.Name : command.Name,
                    Args(command.Params, graph.Capabilities), owner, command.Key) with
                    { VerificationExamples = examples[command.Key].Count() };
        }
    }
}
