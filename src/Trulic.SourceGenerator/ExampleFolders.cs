using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Syntax;
using CompilerSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;
using ConfigEntry = (Trulic.Compiler.Config.TrulicProjectConfig? Config, System.Collections.Generic.IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> Diagnostics, string Path, Microsoft.CodeAnalysis.Text.SourceText? Text);
using ModuleEntry = (Trulic.Compiler.Syntax.ParsedModule? Module, System.Collections.Generic.IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> Diagnostics, string Path, Microsoft.CodeAnalysis.Text.SourceText? Text);

namespace Trulic.SourceGenerator;

/// <summary>The projects whose examples a test project asks for with <c>TrulicExamples="true"</c> on a
/// <c>&lt;ProjectReference&gt;</c> (ADR-0113). <see cref="Projects"/> holds their folders, and <see cref="Reached"/> also
/// the folders of the projects that they reference.</summary>
internal sealed class ExampleFolders(ImmutableArray<string> projects, ImmutableArray<string> reached) : IEquatable<ExampleFolders>
{
    public static readonly ExampleFolders None = new(ImmutableArray<string>.Empty, ImmutableArray<string>.Empty);

    public ImmutableArray<string> Projects { get; } = projects;

    public ImmutableArray<string> Reached { get; } = reached;

    /// <summary>The files that are the test project's own, and not here for their examples.</summary>
    public ImmutableArray<ModuleEntry> Without(ImmutableArray<ModuleEntry> modules, string? projectDir) =>
        Reached.IsEmpty
            ? modules
            : modules.RemoveAll(entry => Reached.Any(folder => Holds(folder, entry.Path))
                && (projectDir is null || !Holds(projectDir, entry.Path)));

    private static bool Holds(string folder, string path) => TrulicSources.RelativeToRoot(folder, path) is not null;

    /// <summary>Adds the examples of each project. A project with an error adds none, because its own build reports the
    /// error.</summary>
    public void Emit(
        Reporter report, ImmutableArray<ModuleEntry> modules, ImmutableArray<ConfigEntry> configs, CancellationToken cancellationToken)
    {
        if (Projects.IsEmpty)
            return;
        report.Context.AddSource(ExampleEmitter.HelperHint, ExampleEmitter.Helper());
        foreach (var folder in Projects)
        {
            if (ProjectBuild.OwnConfig(configs, folder) is not { Config: not null } own || HasError(own.Diagnostics))
                continue;
            var root = TrulicRoot.Open(own.Path, ProjectBuild.FilesOf(modules, configs));
            if (root.IsWorkspace || HasError(TrulicProjectConfigLoader.ApplyOverrides(root.Diagnostics, root.Config)))
                continue;

            var boundaries = ProjectBoundaries.For(root);
            var sources = new HashSet<string>(root.Sources.Concat(boundaries?.ReferenceFiles ?? []), ProjectFolders.Comparer);
            var read = modules
                .Select(entry => (Path: System.IO.Path.GetFullPath(entry.Path), entry.Module, entry.Diagnostics, entry.Text))
                .Where(entry => sources.Contains(entry.Path))
                .GroupBy(entry => entry.Path, ProjectFolders.Comparer)
                .Select(group => group.First())
                .ToList();
            if (read.Any(entry => entry.Module is null || HasError(entry.Diagnostics)))
                continue;
            var parsed = read.Select(entry => entry.Module!).ToList();
            var paths = read.Select(entry => entry.Path).ToList();
            var analysis = SemanticAnalyzer.Analyze(parsed, root.Config, paths, System.IO.Path.GetDirectoryName(own.Path)!, boundaries);
            if (HasError(analysis.ModuleDiagnostics
                .Select(found => TrulicGenerator.ApplyOverride(found.Diagnostic, root.Config))
                .OfType<Trulic.Compiler.Diagnostics.Diagnostic>()))
                continue;

            var references = boundaries is null ? null : ReferenceAnalysis.Own(boundaries, parsed, analysis.Modules, paths).ReferenceModules;
            var config = boundaries?.WithReferencePrefixes(root.Config, analysis.Modules, paths) ?? root.Config;
            var emitted = ExampleEmitter.Emit(
                analysis.Modules, paths, config, analysis.Analyses, name => references?.Contains(name) != true, cancellationToken);
            foreach (var (hintName, source) in emitted.Sources)
                report.Context.AddSource(hintName, source);
            foreach (var (path, failure) in emitted.Failures)
                report.Report(failure, path, read.First(entry => entry.Path == path).Text);
        }
    }

    private static bool HasError(IEnumerable<Trulic.Compiler.Diagnostics.Diagnostic> diagnostics) =>
        diagnostics.Any(static found => found.Severity == CompilerSeverity.Error);

    public bool Equals(ExampleFolders? other) =>
        other is not null
        && Projects.SequenceEqual(other.Projects, StringComparer.Ordinal)
        && Reached.SequenceEqual(other.Reached, StringComparer.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as ExampleFolders);

    public override int GetHashCode() => unchecked((Projects.Length * 397) ^ Reached.Length);
}
