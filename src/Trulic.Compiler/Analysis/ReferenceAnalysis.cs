using System.IO;
using System.Threading;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

/// <summary>What a compile of one project does with the modules of its references (ADR-0050). The CLI and the
/// source generator share it, so both report the same findings for a project.</summary>
public static class ReferenceAnalysis
{
    /// <summary>Which modules of an analysis belong to a referenced project. <see cref="ReferenceModules"/> holds
    /// their resolved names. <see cref="ReferenceNames"/> holds every name a diagnostic of one may carry.
    /// <see cref="Clashes"/> holds one error per module name that two referenced projects declare.</summary>
    public sealed class Ownership
    {
        internal Ownership(ISet<string> referenceModules, ISet<string> referenceNames, IReadOnlyList<Diagnostic> clashes)
        {
            ReferenceModules = referenceModules;
            ReferenceNames = referenceNames;
            Clashes = clashes;
        }

        public ISet<string> ReferenceModules { get; }

        public ISet<string> ReferenceNames { get; }

        public IReadOnlyList<Diagnostic> Clashes { get; }
    }

    /// <summary>A module belongs to the project whose folder holds its file. An own module keeps a name a reference
    /// shares, so the analysis reports a clash between them.</summary>
    /// <param name="written">The modules as parsed.</param>
    /// <param name="resolved">The modules as the analysis resolved their names, in the same order.</param>
    /// <param name="paths">The full path of each module's file, in the same order.</param>
    public static Ownership Own(
        ProjectBoundaries projects,
        IReadOnlyList<ParsedModule> written,
        IReadOnlyList<ParsedModule> resolved,
        IReadOnlyList<string> paths)
    {
        ProjectBoundaries.Project? ReferenceOf(string file) =>
            projects.ProjectOf(file) is { } project && !ReferenceEquals(project, projects.Projects[0]) ? project : null;

        var referenceModules = new HashSet<string>(StringComparer.Ordinal);
        var referenceNames = new HashSet<string>(StringComparer.Ordinal);
        var ownNames = new HashSet<string>(StringComparer.Ordinal);
        var count = Math.Min(Math.Min(written.Count, resolved.Count), paths.Count);
        for (var i = 0; i < count; i++)
        {
            var names = new[] { resolved[i].Name, written[i].Name };
            if (ReferenceOf(paths[i]) is null)
                ownNames.UnionWith(names);
            else
            {
                referenceModules.Add(resolved[i].Name);
                referenceNames.UnionWith(names);
            }
        }
        referenceModules.ExceptWith(ownNames);
        referenceNames.ExceptWith(ownNames);

        // Two referenced projects that declare one module name: each analyzes clean on its own, so only the
        // compile that reads both can see the clash.
        var clashes = Enumerable.Range(0, count)
            .Where(i => referenceModules.Contains(resolved[i].Name))
            .GroupBy(i => resolved[i].Name, StringComparer.Ordinal)
            .Select(group => (Name: group.Key, Projects: group.Select(i => ReferenceOf(paths[i])!.Name).Distinct(StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal).ToList()))
            .Where(clash => clash.Projects.Count > 1)
            .OrderBy(clash => clash.Name, StringComparer.Ordinal)
            .Select(clash => new Diagnostic(
                DiagnosticCodes.DuplicateModule,
                $"Module '{clash.Name}' is declared by the referenced projects {string.Join(" and ", clash.Projects.Select(p => $"'{p}'"))}. Module names must be unique across the projects a compile reads",
                DiagnosticSeverity.Error,
                new SourceLocation(0, 0))
            {
                Help = "rename the module in one of the projects",
            })
            .ToList();
        return new Ownership(referenceModules, referenceNames, clashes);
    }

    /// <summary>Each referenced project analyzed as its own compile would: with its own settings and only the
    /// projects it reaches. One error per project that does not analyze clean.</summary>
    /// <param name="sources">Every file of the compile: its full path, its module when it parsed, and its parse
    /// diagnostics.</param>
    /// <param name="hostChecks">More findings for one reference, from its own modules (as resolved) and their files,
    /// such as a host implementation file that its own build requires.</param>
    public static IEnumerable<ModuleDiagnostic> Failures(
        ProjectBoundaries projects,
        IEnumerable<(string Path, ParsedModule? Module, IReadOnlyList<Diagnostic> Diagnostics)> sources,
        Func<IReadOnlyList<ParsedModule>, IReadOnlyList<string>, IEnumerable<(string? File, Diagnostic Diagnostic)>>? hostChecks,
        CancellationToken cancellationToken) =>
        Failures(projects, sources, hostChecks, cache: null, cancellationToken);

    public static IEnumerable<ModuleDiagnostic> Failures(
        ProjectBoundaries projects,
        IEnumerable<(string Path, ParsedModule? Module, IReadOnlyList<Diagnostic> Diagnostics)> sources,
        Func<IReadOnlyList<ParsedModule>, IReadOnlyList<string>, IEnumerable<(string? File, Diagnostic Diagnostic)>>? hostChecks,
        IDictionary<string, ModuleDiagnostic?>? cache,
        CancellationToken cancellationToken)
    {
        var files = sources.ToList();
        var results = new List<ModuleDiagnostic>();
        foreach (var reference in projects.Projects.Skip(1))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cacheKey = cache is not null ? Config.ProjectFolders.Canonical(reference.Directory) : null;
            if (cacheKey is not null && cache!.TryGetValue(cacheKey, out var cached))
            {
                if (cached is not null)
                    results.Add(cached);
                continue;
            }
            var findings = new List<(ProjectBoundaries.Project, string?, Diagnostic)>();
            var scope = projects.SeenFrom(reference);
            var complete = true;
            var modules = new List<ParsedModule>();
            var paths = new List<string>();
            foreach (var (path, module, fileDiagnostics) in files)
            {
                var project = projects.ProjectOf(path);
                if (project is null || !scope.Projects.Contains(project))
                    continue;
                if (ReferenceEquals(project, reference))
                {
                    complete &= module is not null;
                    findings.AddRange(fileDiagnostics.Select(d => (reference, (string?)path, d)));
                }
                if (module is null)
                    continue;
                modules.Add(module);
                paths.Add(Path.GetFullPath(path));
            }
            if (modules.Count > 0)
            {
                var analysis = SemanticAnalyzer.AnalyzeProject(
                    modules, complete, reference.Config, paths, reference.Directory, scope.Projects.Count > 1 ? scope : null);
                var fileOf = new Dictionary<string, string>(StringComparer.Ordinal);
                for (var i = 0; i < modules.Count; i++)
                    if (ReferenceEquals(projects.ProjectOf(paths[i]), reference))
                    {
                        fileOf[modules[i].Name] = paths[i];
                        if (i < analysis.Modules.Count)
                            fileOf[analysis.Modules[i].Name] = paths[i];
                    }
                foreach (var md in analysis.ModuleDiagnostics)
                    if (md.ModuleName is not null && fileOf.TryGetValue(md.ModuleName, out var file))
                        findings.Add((reference, file, md.Diagnostic));

                if (hostChecks is not null)
                {
                    var own = Enumerable.Range(0, modules.Count).Where(i => ReferenceEquals(projects.ProjectOf(paths[i]), reference)).ToList();
                    findings.AddRange(hostChecks(
                            [.. own.Select(i => i < analysis.Modules.Count ? analysis.Modules[i] : modules[i])],
                            [.. own.Select(i => paths[i])])
                        .Select(found => (reference, found.File, found.Diagnostic)));
                }
            }
            var failure = Failures(findings).FirstOrDefault();
            if (cacheKey is not null)
                cache![cacheKey] = failure;
            if (failure is not null)
                results.Add(failure);
        }
        return results;
    }

    /// <summary>One error per referenced project whose findings hold an error under its own settings.</summary>
    public static IEnumerable<ModuleDiagnostic> Failures(
        IEnumerable<(ProjectBoundaries.Project Project, string? File, Diagnostic Diagnostic)> findings)
    {
        foreach (var group in findings.GroupBy(f => f.Project))
        {
            var errors = group
                .Where(f => Config.TrulicProjectConfigLoader.TryApplyOverride(f.Diagnostic, group.Key.Config, out var kept)
                    && kept.Severity == DiagnosticSeverity.Error)
                .ToList();
            if (errors.Count == 0)
                continue;
            var (_, file, first) = errors[0];
            var at = file is null ? "" : $"{RelativeTo(group.Key.Directory, file)}:{first.Location.Line}:{first.Location.Column}: ";
            yield return new ModuleDiagnostic(null, new Diagnostic(
                DiagnosticCodes.ReferenceDoesNotAnalyze,
                $"The referenced project '{group.Key.Name}' does not analyze clean ({errors.Count} error(s)); the first is {at}{first.Code}: {first.Message}",
                DiagnosticSeverity.Error,
                new SourceLocation(0, 0))
            {
                RestrictedDecision = first.RestrictedDecision,
                Help = $"run `trulic compile` in '{group.Key.Directory}' and fix its errors",
            });
        }
    }

    // netstandard2.0 has no Path.GetRelativePath.
    private static string RelativeTo(string directory, string file)
    {
        var relative = Config.TrulicSources.RelativeToRoot(directory, file);
        return relative is null ? file : relative.Replace('/', Path.DirectorySeparatorChar);
    }
}
