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
    public string Name => Owner is null ? $"{Module}.{Key}" : $"{Module}.{Owner}.{Key}";
    public string Selector => $"{Kind}:{Name}";
}

internal sealed record Declaration(Target Target, string Signature, BuildStamp Revision)
{
    public int? VerificationExamples { get; init; }
    public RulePaths? Paths { get; init; }
}

internal sealed record SourceMap(DocSystem Docs, List<Declaration> Declarations)
{
    public static SourceMap Read(TrulicRoot root, CancellationToken token)
    {
        if (root.HasErrors) throw new InvalidDataException(CommandInput.ErrorCause(root));
        var members = new List<DocMemberBuild>();
        var declarations = new List<Declaration>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var projects = root.IsWorkspace ? CompileCommand.InReferenceOrder(root.Members) : [root];
        foreach (var project in projects)
        {
            if (project.HasErrors) throw new InvalidDataException(CommandInput.ErrorCause(project));
            var boundaries = ProjectBoundaries.For(project);
            var sources = project.Sources.Concat(boundaries?.ReferenceFiles ?? []).Select(path =>
            {
                token.ThrowIfCancellationRequested();
                return ParsedSource.Parse(path, File.ReadAllText(path));
            }).ToArray();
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
                .FirstOrDefault(d => d.Diagnostic.Severity == DiagnosticSeverity.Error)?.Diagnostic is { } error)
                throw new InvalidDataException($"Source analysis failed ({error.Code}). Run 'trulic check --errors-only'.");
            if (run.Analysis is null || sources.Any(s => s.Module is null))
                throw new InvalidDataException("Source analysis failed. Run 'trulic check --errors-only'.");
            var build = DocSystemBuilder.Build(run.Modules, run.Analysis, run.Config ?? config,
                new DocRunFacts { Toolchain = TrulicVersion.Current, ImplDigest = DocsOutput.ImplDigest(run) },
                run.ModuleFiles.Keys.ToHashSet(StringComparer.Ordinal));
            members.Add(new(Path.GetRelativePath(root.Directory, project.Directory).Replace('\\', '/'), build));
            var revision = build.System.Revision!;
            var stamp = new BuildStamp(revision.SourceDigest, EffectiveSetting.DigestOf(EffectiveSetting.Of(run.Config ?? config)),
                revision.ImplDigest, revision.Toolchain);
            foreach (var module in build.System.Modules)
            {
                if (!names.Add(module.Name)) throw new InvalidDataException($"Duplicate module {module.Name}.");
                declarations.AddRange(Entries(module, stamp));
            }
        }
        var docs = root.IsWorkspace ? DocSystemBuilder.Merge(members, root.Config.Trackers) : members.Single().Build.System;
        return new(docs, [.. declarations.OrderBy(d => d.Target.Name, StringComparer.Ordinal).ThenBy(d => d.Target.Kind, StringComparer.Ordinal)]);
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
